(() => {
    const state = {
        activeTab: 'search',
        selectedSearchCat: '',
        hasApiKey: false,
        categories: [],
        manageItems: [],
        currentAiRefIds: [],
        lastExtractedCard: null,
        searchTimer: null,
        weComBots: [],
        ingestImages: [],
        editImages: [],
        aiRefImages: []
    };

    const $ = (sel) => document.querySelector(sel);
    const $$ = (sel) => Array.from(document.querySelectorAll(sel));

    function escapeHtml(str) {
        if (!str) return '';
        return String(str)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function showToast(msg, type = 'info') {
        const container = $('#toastContainer');
        const el = document.createElement('div');
        el.className = `toast ${type}`;
        el.textContent = msg;
        container.appendChild(el);
        setTimeout(() => {
            el.style.opacity = '0';
            el.style.transition = 'opacity 0.25s';
            setTimeout(() => el.remove(), 250);
        }, 2600);
    }

    async function copyToClipboard(text) {
        if (navigator.clipboard && window.isSecureContext) {
            await navigator.clipboard.writeText(text);
            return;
        }
        const ta = document.createElement('textarea');
        ta.value = text;
        ta.style.position = 'fixed';
        ta.style.left = '-9999px';
        document.body.appendChild(ta);
        ta.select();
        document.execCommand('copy');
        ta.remove();
    }

    function resolveAppUrl(url) {
        if (!url) return '';
        const s = String(url);
        if (/^(https?:|data:|blob:)/i.test(s)) return s;
        return s.replace(/^\/+/, '');
    }

    function resolveImageUrl(img) {
        if (!img) return '';
        return resolveAppUrl(img.url || `api/knowledge/images/${img.fileName}`);
    }

    async function apiJson(url, options = {}) {
        const headers = Object.assign({ 'Content-Type': 'application/json' }, options.headers || {});
        const resp = await fetch(resolveAppUrl(url), Object.assign({}, options, { headers }));
        const data = await resp.json().catch(() => ({}));
        if (!resp.ok) {
            throw new Error(data.message || `请求失败 (${resp.status})`);
        }
        return data;
    }

    async function consumeSseStream(url, bodyObj, onEvent) {
        const resp = await fetch(resolveAppUrl(url), {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(bodyObj)
        });
        if (!resp.ok) {
            const err = await resp.json().catch(() => ({}));
            throw new Error(err.message || `请求失败 (${resp.status})`);
        }

        const reader = resp.body.getReader();
        const decoder = new TextDecoder('utf-8');
        let buffer = '';

        while (true) {
            const { value, done } = await reader.read();
            if (done) break;
            buffer += decoder.decode(value, { stream: true });

            const parts = buffer.split('\n\n');
            buffer = parts.pop() || '';

            for (const block of parts) {
                const lines = block.split('\n');
                for (const line of lines) {
                    if (line.startsWith('data:')) {
                        const raw = line.slice(5).trim();
                        if (!raw) continue;
                        try {
                            const evt = JSON.parse(raw);
                            onEvent(evt);
                        } catch { /* ignore */ }
                    }
                }
            }
        }
    }

    async function apiUploadImageOcr(fileOrBlob) {
        const fd = new FormData();
        const fileName = fileOrBlob.name || `screenshot_${Date.now()}.png`;
        fd.append('file', fileOrBlob, fileName);
        const resp = await fetch(resolveAppUrl('api/ocr/upload'), {
            method: 'POST',
            body: fd
        });
        const data = await resp.json().catch(() => ({}));
        if (!resp.ok) {
            throw new Error(data.message || `识图请求失败 (${resp.status})`);
        }
        return data;
    }

    let closeActiveLightbox = null;

    function openImageLightbox(imagesOrUrl, initialIndex = 0) {
        if (typeof closeActiveLightbox === 'function') {
            closeActiveLightbox();
        }

        const rawList = Array.isArray(imagesOrUrl) ? imagesOrUrl : [imagesOrUrl];
        const urls = rawList
            .map(item => (typeof item === 'string' ? item : item?.src || item?.url || ''))
            .filter(Boolean);
        if (urls.length === 0) return;

        let currentIndex = Math.min(Math.max(0, Number(initialIndex) || 0), urls.length - 1);
        const hasMultiple = urls.length > 1;
        const prevActiveEl = document.activeElement;

        const overlay = document.createElement('div');
        overlay.className = `img-lightbox${hasMultiple ? ' has-multiple' : ''}`;
        overlay.tabIndex = -1;
        overlay.setAttribute('role', 'dialog');
        overlay.setAttribute('aria-modal', 'true');
        overlay.setAttribute('aria-label', '图片预览');

        overlay.innerHTML = `
            <div class="img-lightbox-topbar">
                ${hasMultiple ? `<span class="img-lightbox-counter"></span>` : `<span></span>`}
                <div class="img-lightbox-actions">
                    <button type="button" class="img-lightbox-btn img-lightbox-copy" title="复制当前图片到剪贴板">🖼️ 复制配图</button>
                    <button type="button" class="img-lightbox-btn img-lightbox-close" title="关闭预览 (Esc)" aria-label="关闭预览">&times;</button>
                </div>
            </div>
            ${hasMultiple ? `
                <button type="button" class="img-lightbox-nav prev" title="上一张 (←)" aria-label="上一张">
                    <svg viewBox="0 0 24 24" width="24" height="24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"></polyline></svg>
                </button>
            ` : ''}
            <div class="img-lightbox-stage">
                <img class="img-lightbox-main" alt="截图预览" />
            </div>
            ${hasMultiple ? `
                <button type="button" class="img-lightbox-nav next" title="下一张 (→)" aria-label="下一张">
                    <svg viewBox="0 0 24 24" width="24" height="24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"></polyline></svg>
                </button>
                <div class="img-lightbox-thumbs"></div>
            ` : ''}
        `;

        const mainImg = overlay.querySelector('.img-lightbox-main');
        const counterEl = overlay.querySelector('.img-lightbox-counter');
        const thumbsEl = overlay.querySelector('.img-lightbox-thumbs');
        const copyBtn = overlay.querySelector('.img-lightbox-copy');
        const closeBtn = overlay.querySelector('.img-lightbox-close');
        const prevBtn = overlay.querySelector('.img-lightbox-nav.prev');
        const nextBtn = overlay.querySelector('.img-lightbox-nav.next');

        let thumbEls = [];
        if (hasMultiple && thumbsEl) {
            thumbsEl.addEventListener('click', (e) => e.stopPropagation());
            thumbEls = urls.map((u, idx) => {
                const btn = document.createElement('button');
                btn.type = 'button';
                btn.className = 'img-lightbox-thumb';
                btn.title = `第 ${idx + 1} 张`;
                const tImg = document.createElement('img');
                tImg.src = u;
                tImg.alt = `缩略图 ${idx + 1}`;
                btn.appendChild(tImg);
                btn.addEventListener('click', (e) => {
                    e.stopPropagation();
                    goTo(idx);
                });
                thumbsEl.appendChild(btn);
                return btn;
            });
        }

        function updateView() {
            mainImg.src = urls[currentIndex];
            if (counterEl) {
                counterEl.textContent = `${currentIndex + 1} / ${urls.length}`;
            }
            if (thumbEls.length > 0) {
                thumbEls.forEach((btn, idx) => {
                    const active = idx === currentIndex;
                    btn.classList.toggle('active', active);
                    if (active) {
                        btn.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
                    }
                });
            }
        }

        function goTo(index) {
            if (!hasMultiple) return;
            currentIndex = (index + urls.length) % urls.length;
            updateView();
        }

        function onKeyDown(e) {
            if (e.key === 'Escape') {
                e.preventDefault();
                e.stopPropagation();
                close();
            } else if (hasMultiple && e.key === 'ArrowLeft') {
                e.preventDefault();
                e.stopPropagation();
                goTo(currentIndex - 1);
            } else if (hasMultiple && e.key === 'ArrowRight') {
                e.preventDefault();
                e.stopPropagation();
                goTo(currentIndex + 1);
            }
        }

        function close() {
            document.removeEventListener('keydown', onKeyDown, true);
            if (closeActiveLightbox === close) {
                closeActiveLightbox = null;
            }
            overlay.remove();
            if (prevActiveEl && typeof prevActiveEl.focus === 'function' && document.contains(prevActiveEl)) {
                prevActiveEl.focus({ preventScroll: true });
            }
        }

        closeActiveLightbox = close;

        if (prevBtn) {
            prevBtn.addEventListener('click', (e) => {
                e.stopPropagation();
                goTo(currentIndex - 1);
            });
        }
        if (nextBtn) {
            nextBtn.addEventListener('click', (e) => {
                e.stopPropagation();
                goTo(currentIndex + 1);
            });
        }
        closeBtn.addEventListener('click', (e) => {
            e.stopPropagation();
            close();
        });
        copyBtn.addEventListener('click', (e) => {
            e.stopPropagation();
            copyImageToClipboard(urls[currentIndex])
                .then(() => showToast('✓ 已复制配图到剪贴板，可直接去微信/企微 Ctrl+V 粘贴！', 'success'))
                .catch(err => showToast(err.message, 'error'));
        });

        let touchStartX = null;
        let touchStartY = null;
        overlay.addEventListener('touchstart', (e) => {
            if (!hasMultiple || e.touches.length !== 1) return;
            touchStartX = e.touches[0].clientX;
            touchStartY = e.touches[0].clientY;
        }, { passive: true });
        overlay.addEventListener('touchend', (e) => {
            if (!hasMultiple || touchStartX === null || e.changedTouches.length === 0) return;
            const dx = e.changedTouches[0].clientX - touchStartX;
            const dy = e.changedTouches[0].clientY - touchStartY;
            touchStartX = null;
            touchStartY = null;
            if (Math.abs(dx) > 48 && Math.abs(dx) > Math.abs(dy) * 1.2) {
                goTo(dx < 0 ? currentIndex + 1 : currentIndex - 1);
            }
        }, { passive: true });

        overlay.addEventListener('click', (e) => {
            if (e.target === overlay || e.target.classList.contains('img-lightbox-stage')) {
                close();
            }
        });

        document.addEventListener('keydown', onKeyDown, true);
        document.body.appendChild(overlay);
        updateView();
        overlay.focus({ preventScroll: true });
    }

    function openImageLightboxFromElement(imgEl) {
        if (!imgEl) return;
        const groupEl = imgEl.closest('.card-images-strip, .attach-grid, .ocr-preview-strip');
        if (groupEl) {
            const groupImgs = Array.from(groupEl.querySelectorAll('img.zoomable-img, img.ocr-thumb'));
            const urls = groupImgs.map(el => el.currentSrc || el.src).filter(Boolean);
            const idx = groupImgs.indexOf(imgEl);
            if (urls.length > 0) {
                openImageLightbox(urls, idx >= 0 ? idx : 0);
                return;
            }
        }
        openImageLightbox(imgEl.currentSrc || imgEl.src);
    }

    async function uploadCardImageFile(file) {
        const fd = new FormData();
        const fileName = file.name || `guide_${Date.now()}.png`;
        fd.append('file', file, fileName);
        const resp = await fetch(resolveAppUrl('api/knowledge/images/upload'), {
            method: 'POST',
            body: fd
        });
        const data = await resp.json().catch(() => ({}));
        if (!resp.ok) {
            throw new Error(data.message || `图片上传失败 (${resp.status})`);
        }
        return data; // { fileName, url }
    }

    async function copyImageToClipboard(imgUrl) {
        if (!navigator.clipboard || typeof ClipboardItem === 'undefined') {
            throw new Error('当前浏览器不支持直接复制图片，请点击图片放大后右键复制');
        }
        const img = new Image();
        img.crossOrigin = 'anonymous';
        await new Promise((resolve, reject) => {
            img.onload = resolve;
            img.onerror = () => reject(new Error('图片加载失败'));
            img.src = imgUrl;
        });
        const canvas = document.createElement('canvas');
        canvas.width = img.naturalWidth;
        canvas.height = img.naturalHeight;
        canvas.getContext('2d').drawImage(img, 0, 0);
        const pngBlob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/png'));
        await navigator.clipboard.write([new ClipboardItem({ 'image/png': pngBlob })]);
    }

    function renderAttachedImagesGrid(listKey, gridSel) {
        const grid = $(gridSel);
        const list = state[listKey] || [];
        grid.innerHTML = list.map((img, idx) => {
            const tip = list.length > 1
                ? `点击放大预览（第 ${idx + 1}/${list.length} 张，支持左右切换）`
                : '点击放大查看';
            return `
            <div class="attach-thumb-card">
                <img src="${escapeHtml(resolveImageUrl(img))}" class="zoomable-img" title="${tip}" />
                <button type="button" class="attach-remove-btn" data-list-key="${listKey}" data-idx="${idx}" title="移除此配图">&times;</button>
            </div>
        `;
        }).join('');
    }

    function bindAttachImageZone(zoneSel, fileInputSel, listKey, gridSel) {
        const zone = $(zoneSel);
        const fileInput = $(fileInputSel);

        const handleFiles = async (files) => {
            for (const f of files) {
                if (!f.type.startsWith('image/')) continue;
                try {
                    const res = await uploadCardImageFile(f);
                    state[listKey].push({ fileName: res.fileName, url: res.url, caption: '' });
                    renderAttachedImagesGrid(listKey, gridSel);
                    showToast('✓ 已挂载操作指引配图', 'success');
                } catch (err) {
                    showToast(err.message, 'error');
                }
            }
        };

        zone.addEventListener('paste', (e) => {
            const imgs = extractImagesFromClipboardData(e.clipboardData);
            if (imgs.length > 0) {
                e.preventDefault();
                handleFiles(imgs);
            }
        });

        ['dragenter', 'dragover'].forEach(evtName => {
            zone.addEventListener(evtName, (e) => {
                e.preventDefault();
                zone.classList.add('drag-over');
            });
        });
        ['dragleave', 'drop'].forEach(evtName => {
            zone.addEventListener(evtName, (e) => {
                e.preventDefault();
                zone.classList.remove('drag-over');
            });
        });
        zone.addEventListener('drop', (e) => {
            const files = Array.from(e.dataTransfer?.files || []).filter(f => f.type.startsWith('image/'));
            if (files.length > 0) handleFiles(files);
        });

        fileInput.addEventListener('change', (e) => {
            const files = Array.from(e.target.files || []);
            if (files.length > 0) handleFiles(files);
            e.target.value = '';
        });
    }

    /**
     * 处理粘贴/拖拽/选中的截图文件，调用本地离线 OCR 并将文字写入对应文本框
     * @param {File|Blob} imageFile
     * @param {'search'|'ingest'} targetMode
     */
    async function processOcrImageFile(imageFile, targetMode) {
        const strip = targetMode === 'search' ? $('#searchOcrStrip') : $('#ingestOcrStrip');
        const textarea = targetMode === 'search' ? $('#searchInput') : $('#rawChatInput');

        strip.classList.remove('hidden');
        const thumbUrl = URL.createObjectURL(imageFile);
        const chip = document.createElement('div');
        chip.className = 'ocr-chip';
        chip.innerHTML = `
            <img class="ocr-thumb" src="${thumbUrl}" title="点击放大查看原截图" />
            <span class="ocr-chip-label">⏳ 正在本地离线提取截图文字...</span>
            <button type="button" class="ocr-chip-remove" title="移除此截图标记">&times;</button>
        `;
        chip.querySelector('.ocr-chip-remove').addEventListener('click', () => {
            URL.revokeObjectURL(thumbUrl);
            chip.remove();
            if (strip.children.length === 0) strip.classList.add('hidden');
        });
        strip.appendChild(chip);

        const labelEl = chip.querySelector('.ocr-chip-label');

        try {
            const res = await apiUploadImageOcr(imageFile);
            const extracted = (res.text || '').trim();
            if (!extracted) {
                chip.classList.add('err');
                labelEl.textContent = '⚠️ 未在图片中检测到清晰文字';
                showToast('截图中未识别到文字，请确认截图清晰度', 'error');
                return;
            }

            chip.classList.add('done');
            labelEl.textContent = `✓ 已提取 ${res.lineCount} 行文字 (${res.elapsedMs}ms)`;

            if (targetMode === 'search') {
                const cur = textarea.value.trim();
                textarea.value = cur ? `${cur}\n${extracted}` : extracted;
                runInstantSearch();
                showToast('✓ 已离线提取截图报错并自动匹配本地知识库！', 'success');
            } else {
                const block = `\n【企微截图文字】：\n${extracted}\n`;
                const start = textarea.selectionStart ?? textarea.value.length;
                const end = textarea.selectionEnd ?? textarea.value.length;
                const val = textarea.value;
                textarea.value = val.slice(0, start) + block + val.slice(end);
                textarea.focus();
                showToast('✓ 截图文字已离线提取并插入聊天记录', 'success');
            }
        } catch (err) {
            chip.classList.add('err');
            labelEl.textContent = `❌ 识图失败：${err.message}`;
            showToast(err.message, 'error');
        }
    }

    function extractImagesFromClipboardData(clipboardData) {
        const files = [];
        if (!clipboardData || !clipboardData.items) return files;
        for (const item of clipboardData.items) {
            if (item.kind === 'file' && item.type.startsWith('image/')) {
                const f = item.getAsFile();
                if (f) files.push(f);
            }
        }
        return files;
    }

    function bindImageDropAndPaste(textareaSel, dropZoneSel, fileInputSel, targetMode) {
        const textarea = $(textareaSel);
        const dropZone = $(dropZoneSel);
        const fileInput = $(fileInputSel);

        textarea.addEventListener('paste', (e) => {
            const imgs = extractImagesFromClipboardData(e.clipboardData);
            if (imgs.length > 0) {
                const plainText = e.clipboardData.getData('text/plain');
                if (!plainText) {
                    e.preventDefault();
                }
                imgs.forEach(img => processOcrImageFile(img, targetMode));
            }
        });

        ['dragenter', 'dragover'].forEach(evtName => {
            dropZone.addEventListener(evtName, (e) => {
                e.preventDefault();
                dropZone.classList.add('drag-over');
            });
        });
        ['dragleave', 'drop'].forEach(evtName => {
            dropZone.addEventListener(evtName, (e) => {
                e.preventDefault();
                dropZone.classList.remove('drag-over');
            });
        });
        dropZone.addEventListener('drop', (e) => {
            const files = Array.from(e.dataTransfer?.files || []).filter(f => f.type.startsWith('image/'));
            if (files.length === 0) {
                showToast('请拖入图片文件（PNG / JPG / BMP）', 'error');
                return;
            }
            files.forEach(f => processOcrImageFile(f, targetMode));
        });

        fileInput.addEventListener('change', (e) => {
            const files = Array.from(e.target.files || []);
            files.forEach(f => processOcrImageFile(f, targetMode));
            e.target.value = '';
        });
    }

    // ==================== 运行模式标识加载 ====================
    async function loadAppProfile() {
        try {
            const p = await apiJson('/api/settings/profile');
            document.title = `${p.brandTitle} · OpsCopilot (${p.brandTag})`;
            const titleEl = $('#brandTitleText');
            const tagEl = $('#brandTagText');
            if (titleEl) titleEl.textContent = p.brandTitle;
            if (tagEl) {
                tagEl.textContent = p.brandTag;
                tagEl.style.background = p.isPersonal ? '#ecfdf5' : '#eff6ff';
                tagEl.style.color = p.isPersonal ? '#047857' : '#1d4ed8';
            }
        } catch (err) {
            console.error(err);
        }
    }

    // ==================== Tab 切换 ====================
    function switchTab(tabName) {
        state.activeTab = tabName;
        $$('.nav-tab').forEach(btn => btn.classList.toggle('active', btn.dataset.tab === tabName));
        $$('.tab-panel').forEach(panel => panel.classList.toggle('active', panel.id === `panel-${tabName}`));

        if (tabName === 'search') {
            runInstantSearch();
        } else if (tabName === 'manage') {
            loadStatsAndCategories();
            loadManageList();
        }
    }

    // ==================== 统计与分类同步 ====================
    async function loadStatsAndCategories() {
        try {
            const stats = await apiJson('/api/knowledge/stats');
            $('#headerStatsText').textContent = `已沉淀 ${stats.totalItems} 条方案 · 累计一键秒回 ${stats.totalUses} 次`;
            $('#statTotalItems').textContent = stats.totalItems;
            $('#statTotalUses').textContent = stats.totalUses;
            $('#statCategoryCount').textContent = stats.categoryCount;

            state.categories = stats.categories.map(c => c.category);
            renderCategoryControls();
        } catch (err) {
            console.error(err);
        }
    }

    function renderCategoryControls() {
        // 1. 首页搜索胶囊
        const pillsWrap = $('#searchCategoryPills');
        let pillsHtml = `<button class="pill ${state.selectedSearchCat === '' ? 'active' : ''}" data-cat="">全部模块</button>`;
        for (const cat of state.categories) {
            const active = state.selectedSearchCat === cat ? 'active' : '';
            pillsHtml += `<button class="pill ${active}" data-cat="${escapeHtml(cat)}">${escapeHtml(cat)}</button>`;
        }
        pillsWrap.innerHTML = pillsHtml;

        // 2. Datalist 自动补全
        $('#categoryDatalist').innerHTML = state.categories
            .map(c => `<option value="${escapeHtml(c)}"></option>`)
            .join('');

        // 3. 管理页与汇总下拉框
        const curManageCat = $('#manageCategoryFilter').value;
        const curSummaryCat = $('#summaryCategorySelect').value;
        const optionsHtml = `<option value="">全部分类</option>` +
            state.categories.map(c => `<option value="${escapeHtml(c)}">${escapeHtml(c)}</option>`).join('');

        $('#manageCategoryFilter').innerHTML = optionsHtml;
        $('#manageCategoryFilter').value = curManageCat;

        $('#summaryCategorySelect').innerHTML = optionsHtml;
        $('#summaryCategorySelect').value = curSummaryCat;
    }

    // ==================== 知识卡渲染 ====================
    function renderKnowledgeCards(container, results, isSearchMode = true) {
        if (!results || results.length === 0) {
            container.innerHTML = `
                <div class="empty-state">
                    <div style="font-size:15px;font-weight:600;margin-bottom:6px;">暂未找到匹配的本地运维知识卡</div>
                    <div style="font-size:13px;">你可以点击上方「✨ AI 智能语义拟答」尝试跨条目推理，或解决后前往「随手收录」沉淀新方案。</div>
                </div>`;
            return;
        }

        container.innerHTML = results.map(entry => {
            const item = isSearchMode ? entry.item : entry;
            const score = isSearchMode ? entry.score : 0;
            const matchedTerms = isSearchMode ? (entry.matchedTerms || []) : [];

            const kwArray = (item.keywords || '')
                .split(/[,，;；|、\n]/)
                .map(s => s.trim())
                .filter(Boolean);

            const kwHtml = kwArray.map(kw => {
                const isHit = matchedTerms.some(m => kw.toLowerCase().includes(m.toLowerCase()) || m.toLowerCase().includes(kw.toLowerCase()));
                return `<span class="kw-tag ${isHit ? 'matched' : ''}">${escapeHtml(kw)}</span>`;
            }).join('');

            const notesHtml = item.rootCauseNotes
                ? `<div class="kb-notes-box"><strong>🔒 内部根因备忘：</strong>${escapeHtml(item.rootCauseNotes)}</div>`
                : '';

            const images = item.images || [];
            const imagesHtml = images.length > 0
                ? `<div class="card-images-strip">
                    ${images.map((img, idx) => {
                        const url = escapeHtml(resolveImageUrl(img));
                        const tip = images.length > 1
                            ? `点击放大预览（第 ${idx + 1}/${images.length} 张，支持左右切换）`
                            : '点击放大查看';
                        return `
                            <div class="card-img-item">
                                <img src="${url}" class="zoomable-img" title="${tip}" />
                                <button type="button" class="copy-img-btn" data-img-url="${url}">🖼️ 复制配图</button>
                            </div>
                        `;
                    }).join('')}
                   </div>`
                : '';

            const scoreBadge = score > 0
                ? `<span class="badge-score">匹配度 ${score}</span>`
                : '';

            return `
                <article class="kb-card" data-id="${item.id}">
                    <div class="kb-card-top">
                        <div class="kb-card-title">${escapeHtml(item.title)}</div>
                        <div class="kb-badges">
                            ${scoreBadge}
                            <span class="badge-cat">${escapeHtml(item.category)}</span>
                            <span class="badge-use" id="use-badge-${item.id}">复用 ${item.useCount} 次</span>
                        </div>
                    </div>
                    ${kwHtml ? `<div class="kb-keywords">${kwHtml}</div>` : ''}
                    <div class="kb-reply-box">${escapeHtml(item.standardReply)}</div>
                    ${imagesHtml}
                    ${notesHtml}
                    <div class="kb-card-footer">
                        <span class="kb-time">更新于 ${escapeHtml(item.updatedAt)}</span>
                        <div class="kb-card-btns">
                            <button class="btn btn-ghost btn-sm btn-edit-card" data-id="${item.id}">编辑</button>
                            <button class="btn btn-outline btn-sm btn-send-wecom-card" data-id="${item.id}">📢 发到企微群</button>
                            <button class="btn btn-success btn-sm btn-copy-reply" data-id="${item.id}">📋 一键复制标准回复</button>
                        </div>
                    </div>
                </article>
            `;
        }).join('');
    }

    // ==================== TAB 1: 秒搜 & AI 拟答 ====================
    async function runInstantSearch() {
        const q = $('#searchInput').value.trim();
        const cat = state.selectedSearchCat;
        try {
            const url = `/api/knowledge/search?q=${encodeURIComponent(q)}&category=${encodeURIComponent(cat)}&topK=16`;
            const results = await apiJson(url);
            $('#searchResultTitle').textContent = q
                ? `即时匹配到 ${results.length} 条相关历史经验`
                : (cat ? `【${cat}】分类下的常用知识卡 (${results.length})` : `高频常用知识卡 (${results.length})`);
            renderKnowledgeCards($('#searchResultsList'), results, true);
        } catch (err) {
            showToast(err.message, 'error');
        }
    }

    async function handleCopyCardReply(id, btnEl) {
        try {
            const item = await apiJson(`/api/knowledge/${id}`);
            await copyToClipboard(item.standardReply);
            const res = await apiJson(`/api/knowledge/${id}/use`, { method: 'POST' });

            const badge = document.getElementById(`use-badge-${id}`);
            if (badge) badge.textContent = `复用 ${res.useCount} 次`;

            if (btnEl) {
                const oldText = btnEl.textContent;
                btnEl.textContent = '✓ 已复制！去企微粘贴';
                setTimeout(() => { btnEl.textContent = oldText; }, 1800);
            }
            showToast('✓ 已复制标准回复话术，切回企业微信粘贴即可！', 'success');
            loadStatsAndCategories();
        } catch (err) {
            showToast(err.message, 'error');
        }
    }

    async function runAiAsk() {
        const question = $('#searchInput').value.trim();
        if (!question) {
            showToast('请先输入或粘贴同事发来的问题', 'error');
            $('#searchInput').focus();
            return;
        }
        if (!state.hasApiKey) {
            showToast('请先配置 DeepSeek API Key', 'error');
            openSettingsModal();
            return;
        }

        const panel = $('#aiAnswerPanel');
        const editor = $('#aiAnswerText');
        const statusEl = $('#aiAskStatusText');
        const refsBar = $('#aiRefsBar');
        const refsChips = $('#aiRefsChips');
        const refImagesBar = $('#aiRefImagesBar');
        const refImagesGrid = $('#aiRefImagesGrid');
        const btn = $('#btnAiAsk');

        panel.classList.remove('hidden');
        refsBar.classList.add('hidden');
        refsChips.innerHTML = '';
        refImagesBar.classList.add('hidden');
        refImagesGrid.innerHTML = '';
        editor.value = '';
        state.currentAiRefIds = [];
        state.aiRefImages = [];
        statusEl.textContent = '正在跨条目检索本地知识库并拟定回复...';
        btn.disabled = true;

        try {
            await consumeSseStream('/api/ai/ask-stream', { question }, (evt) => {
                if (evt.type === 'meta') {
                    const refs = evt.referencedItems || [];
                    state.currentAiRefIds = refs.map(r => r.id);
                    if (refs.length > 0) {
                        refsBar.classList.remove('hidden');
                        refsChips.innerHTML = refs.map(r =>
                            `<span class="ref-chip" data-edit-id="${r.id}" title="点击查看/编辑该原卡片">#${r.id} ${escapeHtml(r.title)}</span>`
                        ).join('');

                        const collectedImgs = [];
                        for (const r of refs) {
                            for (const img of (r.images || [])) {
                                if (!collectedImgs.some(x => x.fileName === img.fileName)) {
                                    collectedImgs.push(img);
                                }
                            }
                        }
                        state.aiRefImages = collectedImgs;
                        if (collectedImgs.length > 0) {
                            refImagesBar.classList.remove('hidden');
                            refImagesGrid.innerHTML = collectedImgs.map((img, idx) => {
                                const url = escapeHtml(resolveImageUrl(img));
                                const tip = collectedImgs.length > 1
                                    ? `点击放大预览（第 ${idx + 1}/${collectedImgs.length} 张，支持左右切换）`
                                    : '点击放大查看';
                                return `
                                    <div class="card-img-item">
                                        <img src="${url}" class="zoomable-img" title="${tip}" />
                                        <div class="card-img-actions">
                                            <label class="checkbox-inline" style="font-size:11px;">
                                                <input type="checkbox" class="ai-ref-img-check" value="${escapeHtml(img.fileName)}" checked />
                                                <span>发群</span>
                                            </label>
                                            <button type="button" class="copy-img-btn" data-img-url="${url}" style="width:auto;padding:2px 6px;">复制</button>
                                        </div>
                                    </div>
                                `;
                            }).join('');
                        }

                        statusEl.textContent = `已命中 ${refs.length} 条历史经验，正在生成企微回复...`;
                    } else {
                        statusEl.textContent = '库中暂无直接匹配记录';
                    }
                } else if (evt.type === 'delta' && evt.content) {
                    editor.value += evt.content;
                } else if (evt.type === 'done') {
                    statusEl.textContent = state.currentAiRefIds.length > 0
                        ? '✓ 拟答完成（可直接一键复制，也可在框内微调文字后复制）'
                        : '提示：当前知识库未收录该问题';
                } else if (evt.type === 'error') {
                    statusEl.textContent = '生成出错';
                    showToast(evt.message || 'AI 拟答失败', 'error');
                }
            });
        } catch (err) {
            statusEl.textContent = '请求异常';
            showToast(err.message, 'error');
        } finally {
            btn.disabled = false;
        }
    }

    // ==================== TAB 2: 随手收录 & 防重融合 ====================
    async function runExtractChat() {
        const rawChatText = $('#rawChatInput').value.trim();
        if (!rawChatText) {
            showToast('请先粘贴企微聊天记录或排障笔记', 'error');
            $('#rawChatInput').focus();
            return;
        }
        if (!state.hasApiKey) {
            showToast('请先配置 DeepSeek API Key', 'error');
            openSettingsModal();
            return;
        }

        const btn = $('#btnExtractChat');
        const oldLabel = btn.textContent;
        btn.disabled = true;
        btn.textContent = '⏳ DeepSeek 正在清洗提炼...';

        try {
            const res = await apiJson('/api/ai/extract', {
                method: 'POST',
                body: JSON.stringify({ rawChatText })
            });

            state.lastExtractedCard = res.card;
            setIngestFormValues(res.card, null);
            renderSimilarAlerts(res.similarItems || []);
            showToast('✓ 已自动提炼为标准知识卡，确认无误后点击保存即可', 'success');
        } catch (err) {
            showToast(err.message, 'error');
        } finally {
            btn.disabled = false;
            btn.textContent = oldLabel;
        }
    }

    function setIngestFormValues(card, targetId = null) {
        $('#ingestTargetId').value = targetId ? String(targetId) : '';
        $('#cardTitle').value = card.title || '';
        $('#cardCategory').value = card.category || '通用问题';
        $('#cardKeywords').value = card.keywords || '';
        $('#cardRootCause').value = card.rootCauseNotes || '';
        $('#cardReply').value = card.standardReply || '';

        if (targetId) {
            $('#ingestFormHeading').textContent = `2. 正在合并更新已有知识卡 (#${targetId})`;
            $('#ingestFormModeDesc').textContent = '保存后将直接升级该旧卡片，不会产生重复条目';
            $('#btnSaveIngestCard').textContent = `💾 确认更新旧知识卡 (#${targetId})`;
            $('#btnCancelMergeMode').classList.remove('hidden');
        } else {
            $('#ingestFormHeading').textContent = '2. 确认或微调知识卡（可手动直接录入）';
            $('#ingestFormModeDesc').textContent = '当前模式：新建知识卡入库';
            $('#btnSaveIngestCard').textContent = '💾 保存到知识库';
            $('#btnCancelMergeMode').classList.add('hidden');
        }
    }

    function renderSimilarAlerts(similarItems) {
        const box = $('#similarAlertBox');
        const list = $('#similarItemsList');
        if (!similarItems || similarItems.length === 0) {
            box.classList.add('hidden');
            list.innerHTML = '';
            return;
        }

        box.classList.remove('hidden');
        list.innerHTML = similarItems.map(s => `
            <div class="similar-item">
                <div>
                    <div class="similar-item-title">[#${s.item.id}] ${escapeHtml(s.item.title)}</div>
                    <div class="similar-item-sub">分类：${escapeHtml(s.item.category)} · 已复用 ${s.item.useCount} 次 · 相似度评分 ${s.score}</div>
                </div>
                <button type="button" class="btn btn-outline btn-sm btn-smart-merge" data-id="${s.item.id}">
                    🔀 AI 融合到该旧卡
                </button>
            </div>
        `).join('');
    }

    async function handleSmartMerge(existingId, btnEl) {
        const newCard = {
            title: $('#cardTitle').value.trim(),
            category: $('#cardCategory').value.trim(),
            keywords: $('#cardKeywords').value.trim(),
            rootCauseNotes: $('#cardRootCause').value.trim(),
            standardReply: $('#cardReply').value.trim()
        };

        const oldText = btnEl.textContent;
        btnEl.disabled = true;
        btnEl.textContent = '⏳ 正在智能融合...';

        try {
            const merged = await apiJson('/api/ai/smart-merge', {
                method: 'POST',
                body: JSON.stringify({ existingId, newCard })
            });
            setIngestFormValues(merged, existingId);
            showToast(`✓ 已与旧卡 #${existingId} 智能融合，请检查右侧表单后点击保存`, 'success');
        } catch (err) {
            showToast(err.message, 'error');
        } finally {
            btnEl.disabled = false;
            btnEl.textContent = oldText;
        }
    }

    async function handleSaveIngestForm(e) {
        e.preventDefault();
        const targetId = $('#ingestTargetId').value.trim();
        const payload = {
            title: $('#cardTitle').value.trim(),
            category: $('#cardCategory').value.trim() || '通用问题',
            keywords: $('#cardKeywords').value.trim(),
            rootCauseNotes: $('#cardRootCause').value.trim(),
            standardReply: $('#cardReply').value.trim(),
            sourceRawText: $('#rawChatInput').value.trim(),
            images: state.ingestImages.map(i => ({ fileName: i.fileName, caption: i.caption || '' }))
        };

        if (!payload.title || !payload.standardReply) {
            showToast('问题标题和标准回复话术不能为空', 'error');
            return;
        }

        try {
            if (targetId) {
                await apiJson(`/api/knowledge/${targetId}`, {
                    method: 'PUT',
                    body: JSON.stringify(payload)
                });
                showToast(`✓ 已成功合并更新知识卡 #${targetId}`, 'success');
            } else {
                await apiJson('/api/knowledge', {
                    method: 'POST',
                    body: JSON.stringify(payload)
                });
                showToast('✓ 新知识卡已入库，下次可秒搜秒回！', 'success');
            }

            $('#rawChatInput').value = '';
            $('#ingestOcrStrip').innerHTML = '';
            $('#ingestOcrStrip').classList.add('hidden');
            $('#similarAlertBox').classList.add('hidden');
            state.ingestImages = [];
            renderAttachedImagesGrid('ingestImages', '#ingestImagesGrid');
            setIngestFormValues({ title: '', category: '', keywords: '', rootCauseNotes: '', standardReply: '' }, null);
            loadStatsAndCategories();
        } catch (err) {
            showToast(err.message, 'error');
        }
    }

    // ==================== TAB 3: 管理与汇总 ====================
    async function loadManageList() {
        const cat = $('#manageCategoryFilter').value;
        const sortBy = $('#manageSortFilter').value;
        try {
            const items = await apiJson(`/api/knowledge?category=${encodeURIComponent(cat)}&sortBy=${encodeURIComponent(sortBy)}`);
            state.manageItems = items;
            applyManageKeywordFilter();
        } catch (err) {
            showToast(err.message, 'error');
        }
    }

    function applyManageKeywordFilter() {
        const kw = $('#manageKeywordFilter').value.trim().toLowerCase();
        const filtered = !kw
            ? state.manageItems
            : state.manageItems.filter(i =>
                i.title.toLowerCase().includes(kw) ||
                i.keywords.toLowerCase().includes(kw) ||
                i.standardReply.toLowerCase().includes(kw) ||
                i.rootCauseNotes.toLowerCase().includes(kw)
            );
        renderKnowledgeCards($('#manageKnowledgeList'), filtered, false);
    }

    async function runAiSummary() {
        if (!state.hasApiKey) {
            showToast('请先配置 DeepSeek API Key', 'error');
            openSettingsModal();
            return;
        }

        const mode = $('#summaryModeSelect').value;
        const category = $('#summaryCategorySelect').value;
        const topN = parseInt($('#summaryTopNSelect').value, 10) || 20;
        const output = $('#summaryOutputText');
        const btn = $('#btnRunSummary');

        output.value = '';
        btn.disabled = true;
        btn.textContent = '⏳ 正在汇总生成...';

        try {
            await consumeSseStream('/api/ai/summary-stream', { mode, category, topN }, (evt) => {
                if (evt.type === 'delta' && evt.content) {
                    output.value += evt.content;
                } else if (evt.type === 'done') {
                    showToast('✓ 汇总报告生成完成！', 'success');
                } else if (evt.type === 'error') {
                    showToast(evt.message || '生成失败', 'error');
                }
            });
        } catch (err) {
            showToast(err.message, 'error');
        } finally {
            btn.disabled = false;
            btn.textContent = '✨ 开始生成';
        }
    }

    // ==================== 企业微信群机器人管理与发送 ====================
    async function loadWeComBots() {
        try {
            const bots = await apiJson('/api/wecom/bots');
            state.weComBots = bots;
            renderWeComBotSelectors();
            renderSettingsBotList();
        } catch (err) {
            console.error(err);
        }
    }

    function renderWeComBotSelectors() {
        const bots = state.weComBots;
        const html = bots.length > 0
            ? bots.map(b => `<option value="${b.id}" ${b.isDefault ? 'selected' : ''}>${escapeHtml(b.name)}${b.isDefault ? ' (默认)' : ''}</option>`).join('')
            : '<option value="">未配置企微群机器人</option>';

        const aiSelect = $('#aiSendBotSelect');
        const modalSelect = $('#modalWeComBotSelect');
        if (aiSelect) aiSelect.innerHTML = html;
        if (modalSelect) modalSelect.innerHTML = html;
    }

    function renderSettingsBotList() {
        const listEl = $('#settingsBotList');
        if (!listEl) return;

        if (state.weComBots.length === 0) {
            listEl.innerHTML = '<div class="field-help">暂无群机器人，请在下方添加</div>';
            return;
        }

        listEl.innerHTML = state.weComBots.map(b => `
            <div class="wecom-bot-item">
                <div class="wecom-bot-info">
                    <div class="wecom-bot-name">
                        <span>${escapeHtml(b.name)}</span>
                        ${b.isDefault ? '<span class="badge-cat">默认</span>' : ''}
                    </div>
                    <div class="wecom-bot-url" title="${escapeHtml(b.webhookUrl)}">${escapeHtml(b.webhookUrl)}</div>
                </div>
                <div style="display:flex;gap:4px;flex-shrink:0;">
                    ${!b.isDefault ? `<button type="button" class="btn btn-ghost btn-sm btn-bot-default" data-id="${b.id}">设为默认</button>` : ''}
                    <button type="button" class="btn btn-danger-ghost btn-sm btn-bot-del" data-id="${b.id}">删除</button>
                </div>
            </div>
        `).join('');
    }

    async function openWeComSendModalForCard(cardId) {
        if (state.weComBots.length === 0) {
            showToast('请先在右上角【设置】中添加企业微信群机器人', 'error');
            openSettingsModal();
            return;
        }
        try {
            const item = await apiJson(`/api/knowledge/${cardId}`);
            $('#wecomSendKnowledgeId').value = item.id;
            $('#modalWeComContent').value = item.standardReply || '';
            $('#modalWeComMentionTargets').value = '';
            $('#modalWeComMentionAll').checked = false;

            const imgs = item.images || [];
            const imgBox = $('#modalWeComImagesBox');
            const imgGrid = $('#modalWeComImagesGrid');
            if (imgs.length > 0) {
                imgBox.classList.remove('hidden');
                imgGrid.innerHTML = imgs.map((img, idx) => {
                    const url = escapeHtml(resolveImageUrl(img));
                    const tip = imgs.length > 1
                        ? `点击放大预览（第 ${idx + 1}/${imgs.length} 张，支持左右切换）`
                        : '点击放大查看';
                    return `
                        <div class="card-img-item">
                            <img src="${url}" class="zoomable-img" title="${tip}" />
                            <label class="checkbox-inline" style="font-size:11.5px;">
                                <input type="checkbox" class="modal-wecom-img-check" value="${escapeHtml(img.fileName)}" checked />
                                <span>一并发送</span>
                            </label>
                        </div>
                    `;
                }).join('');
            } else {
                imgBox.classList.add('hidden');
                imgGrid.innerHTML = '';
            }

            renderWeComBotSelectors();
            $('#wecomSendModal').classList.remove('hidden');
        } catch (err) {
            showToast(err.message, 'error');
        }
    }

    async function sendAiDraftToWeCom() {
        const botId = Number($('#aiSendBotSelect').value);
        const content = $('#aiAnswerText').value.trim();
        const msgType = $('#aiSendMsgType').value;
        const mentionTargets = $('#aiSendMentionInput').value.trim();

        if (!botId) {
            showToast('请先在右上角【设置】中配置企微群机器人', 'error');
            openSettingsModal();
            return;
        }
        if (!content) {
            showToast('暂无可发送的回复内容', 'error');
            return;
        }

        const bot = state.weComBots.find(b => b.id === botId);
        const botName = bot ? bot.name : '目标群';
        const imageFileNames = $$('.ai-ref-img-check:checked').map(el => el.value);

        const formatLabel = msgType === 'markdown' ? 'Markdown 排版' : '普通文本';
        const mentionLabel = mentionTargets ? `\n@提醒对象：${mentionTargets}` : '';
        const imgLabel = imageFileNames.length > 0 ? `\n附带配图：${imageFileNames.length} 张` : '';
        if (!confirm(`确认发送到【${botName}】（${formatLabel}）吗？${mentionLabel}${imgLabel}\n\n（系统会自动过滤【排查/执行 SQL】及以下内部内容，不会发给群成员）`)) {
            return;
        }

        const btn = $('#btnSendAiToWeCom');
        const oldText = btn.textContent;
        btn.disabled = true;
        btn.textContent = '⏳ 发送中...';

        try {
            const res = await apiJson('/api/wecom/send', {
                method: 'POST',
                body: JSON.stringify({ botId, content, msgType, mentionAll: false, mentionTargets, imageFileNames })
            });
            for (const refId of state.currentAiRefIds) {
                apiJson(`/api/knowledge/${refId}/use`, { method: 'POST' }).catch(() => {});
            }
            showToast(`✓ ${res.message}`, 'success');
            setTimeout(loadStatsAndCategories, 300);
        } catch (err) {
            showToast(err.message, 'error');
        } finally {
            btn.disabled = false;
            btn.textContent = oldText;
        }
    }

    // ==================== 编辑弹窗 & 设置弹窗 ====================
    async function openEditCardModal(id) {
        try {
            const item = await apiJson(`/api/knowledge/${id}`);
            $('#editCardId').value = item.id;
            $('#editCardTitle').value = item.title;
            $('#editCardCategory').value = item.category;
            $('#editCardKeywords').value = item.keywords;
            $('#editCardRootCause').value = item.rootCauseNotes;
            $('#editCardReply').value = item.standardReply;
            state.editImages = (item.images || []).map(img => ({
                fileName: img.fileName,
                url: resolveImageUrl(img),
                caption: img.caption || ''
            }));
            renderAttachedImagesGrid('editImages', '#editImagesGrid');
            $('#editCardModal').classList.remove('hidden');
        } catch (err) {
            showToast(err.message, 'error');
        }
    }

    async function loadSettingsStatus() {
        try {
            const dto = await apiJson('/api/settings');
            state.hasApiKey = dto.hasApiKey;
            $('#apiStatusDot').classList.toggle('online', dto.hasApiKey);
            $('#apiStatusLabel').textContent = dto.hasApiKey ? 'DeepSeek 已就绪' : '配置 API Key';

            $('#settingBaseUrl').value = dto.baseUrl || 'https://api.deepseek.com';
            $('#settingModelName').value = dto.modelName || 'deepseek-chat';
            $('#settingReplyTone').value = dto.replyTone || '';
            $('#settingApiKey').value = '';
            $('#settingKeyStatusText').textContent = dto.hasApiKey
                ? `当前已保存密钥：${dto.apiKeyMasked}（留空则保持原密钥不变）`
                : '尚未保存 API Key，请输入你的 DeepSeek 密钥（sk-...）';
        } catch (err) {
            console.error(err);
        }
    }

    async function loadAiBotStatusAndConfig() {
        try {
            const [status, cfg] = await Promise.all([
                apiJson('/api/aibot/status'),
                apiJson('/api/aibot/config')
            ]);

            const dot = $('#aiBotStatusDot');
            const label = $('#aiBotStatusLabel');
            if (dot && label) {
                dot.classList.toggle('online', Boolean(status.isConnected));
                label.textContent = status.isConnected
                    ? `企微机器人在线${status.handledCount > 0 ? ` (${status.handledCount})` : ''}`
                    : `企微机器人: ${status.stateText}`;
            }

            const stateEl = $('#modalAiBotStateText');
            if (stateEl) {
                stateEl.textContent = status.isConnected
                    ? `🟢 ${status.stateText} · 已处理 ${status.handledCount} 次提问`
                    : `🟠 ${status.stateText}${status.lastError ? `（${status.lastError}）` : ''}`;
            }

            if ($('#settingAiBotEnabled')) $('#settingAiBotEnabled').checked = cfg.enabled;
            if ($('#settingAiBotId')) $('#settingAiBotId').value = cfg.botId || '';
            if ($('#settingAiBotSecret')) $('#settingAiBotSecret').value = '';
            if ($('#settingAiBotSecretHint')) {
                $('#settingAiBotSecretHint').textContent = cfg.hasSecret
                    ? `已保存 Secret：${cfg.secretMasked}（留空保持不变）`
                    : '尚未配置 Secret';
            }
        } catch (err) {
            console.error(err);
        }
    }

    function openSettingsModal() {
        $('#testConnResultBox').classList.add('hidden');
        loadSettingsStatus();
        loadAiBotStatusAndConfig();
        $('#settingsModal').classList.remove('hidden');
        setTimeout(() => $('#settingApiKey').focus(), 60);
    }

    // ==================== 事件绑定 ====================
    function bindEvents() {
        // 顶部 Tab 切换
        $$('.nav-tab').forEach(btn => {
            btn.addEventListener('click', () => switchTab(btn.dataset.tab));
        });

        // 全局快捷键 Alt+1/2/3
        document.addEventListener('keydown', (e) => {
            if (e.altKey && e.key === '1') { e.preventDefault(); switchTab('search'); $('#searchInput').focus(); }
            if (e.altKey && e.key === '2') { e.preventDefault(); switchTab('ingest'); $('#rawChatInput').focus(); }
            if (e.altKey && e.key === '3') { e.preventDefault(); switchTab('manage'); }
        });

        // 搜索输入防抖即时搜 + Ctrl+Enter AI 拟答
        $('#searchInput').addEventListener('input', () => {
            clearTimeout(state.searchTimer);
            state.searchTimer = setTimeout(runInstantSearch, 140);
        });
        $('#searchInput').addEventListener('keydown', (e) => {
            if (e.ctrlKey && e.key === 'Enter') {
                e.preventDefault();
                runAiAsk();
            }
        });

        // 绑定搜索框与聊天收录框的 Ctrl+V 截图粘贴、拖拽、选图离线 OCR
        bindImageDropAndPaste('#searchInput', '#searchDropZone', '#searchImageFileInput', 'search');
        bindImageDropAndPaste('#rawChatInput', '#ingestDropZone', '#ingestImageFileInput', 'ingest');
        // 绑定知识卡操作指引配图区（Ctrl+V 贴图/拖拽/选图直接挂载）
        bindAttachImageZone('#ingestImagesZone', '#ingestImagesFileInput', 'ingestImages', '#ingestImagesGrid');
        bindAttachImageZone('#editImagesZone', '#editImagesFileInput', 'editImages', '#editImagesGrid');

        $('#btnPasteQuestion').addEventListener('click', async () => {
            try {
                if (navigator.clipboard && navigator.clipboard.read) {
                    const items = await navigator.clipboard.read();
                    let handledImage = false;
                    for (const item of items) {
                        const imgType = item.types.find(t => t.startsWith('image/'));
                        if (imgType) {
                            const blob = await item.getType(imgType);
                            processOcrImageFile(blob, 'search');
                            handledImage = true;
                        }
                    }
                    if (handledImage) return;
                }
                const text = await navigator.clipboard.readText();
                if (text) {
                    $('#searchInput').value = text;
                    runInstantSearch();
                }
            } catch {
                $('#searchInput').focus();
                showToast('请在输入框内按 Ctrl + V 粘贴文字或截图', 'info');
            }
        });

        $('#btnClearQuestion').addEventListener('click', () => {
            $('#searchInput').value = '';
            $('#searchOcrStrip').innerHTML = '';
            $('#searchOcrStrip').classList.add('hidden');
            $('#aiAnswerPanel').classList.add('hidden');
            runInstantSearch();
            $('#searchInput').focus();
        });

        $('#searchCategoryPills').addEventListener('click', (e) => {
            const pill = e.target.closest('.pill');
            if (!pill) return;
            state.selectedSearchCat = pill.dataset.cat || '';
            $$('#searchCategoryPills .pill').forEach(p => p.classList.toggle('active', p === pill));
            runInstantSearch();
        });

        $('#btnAiAsk').addEventListener('click', runAiAsk);
        $('#btnCloseAiPanel').addEventListener('click', () => $('#aiAnswerPanel').classList.add('hidden'));

        $('#btnSendAiToWeCom').addEventListener('click', sendAiDraftToWeCom);

        $('#btnCopyAiAnswer').addEventListener('click', async () => {
            const text = $('#aiAnswerText').value.trim();
            if (!text) return;
            await copyToClipboard(text);
            for (const refId of state.currentAiRefIds) {
                apiJson(`/api/knowledge/${refId}/use`, { method: 'POST' }).catch(() => {});
            }
            showToast('✓ 已复制 AI 拟定的回复，切回企业微信粘贴发送吧！', 'success');
            setTimeout(loadStatsAndCategories, 300);
        });

        $('#aiRefsChips').addEventListener('click', (e) => {
            const chip = e.target.closest('[data-edit-id]');
            if (chip) openEditCardModal(chip.dataset.editId);
        });

        // 卡片列表事件代理（一键复制 & 编辑）
        document.body.addEventListener('click', (e) => {
            const copyBtn = e.target.closest('.btn-copy-reply');
            if (copyBtn) {
                handleCopyCardReply(copyBtn.dataset.id, copyBtn);
                return;
            }
            const editBtn = e.target.closest('.btn-edit-card');
            if (editBtn) {
                openEditCardModal(editBtn.dataset.id);
                return;
            }
            const sendWeComBtn = e.target.closest('.btn-send-wecom-card');
            if (sendWeComBtn) {
                openWeComSendModalForCard(sendWeComBtn.dataset.id);
                return;
            }
            const zoomImg = e.target.closest('.zoomable-img, .ocr-thumb');
            if (zoomImg) {
                openImageLightboxFromElement(zoomImg);
                return;
            }
            const copyImgBtn = e.target.closest('.copy-img-btn');
            if (copyImgBtn) {
                copyImageToClipboard(copyImgBtn.dataset.imgUrl)
                    .then(() => showToast('✓ 已复制配图到剪贴板，可直接去微信/企微 Ctrl+V 粘贴！', 'success'))
                    .catch(err => showToast(err.message, 'error'));
                return;
            }
            const removeAttachBtn = e.target.closest('.attach-remove-btn');
            if (removeAttachBtn) {
                const key = removeAttachBtn.dataset.listKey;
                const idx = Number(removeAttachBtn.dataset.idx);
                if (state[key]) {
                    state[key].splice(idx, 1);
                    renderAttachedImagesGrid(key, key === 'ingestImages' ? '#ingestImagesGrid' : '#editImagesGrid');
                }
                return;
            }
            const mergeBtn = e.target.closest('.btn-smart-merge');
            if (mergeBtn) {
                handleSmartMerge(Number(mergeBtn.dataset.id), mergeBtn);
            }
        });

        // TAB 2: 随手收录
        $('#btnFillDemoChat').addEventListener('click', () => {
            $('#rawChatInput').value = `李明 10:15\n你好，我在采购系统做入库单确认的时候报错了，弹窗提示：【ERR_PERIOD_CLOSED：当前会计期间 2026-11 已关账，禁止跨期入库】，这单子急着入库怎么弄啊？\n\n我 10:18\n每月2号财务会把上个月的账期关掉。你打开入库单详情，把右上角的【入库过账日期】从11月改成今天（12月当前日期），保存后再点确认入库就可以了。如果财务要求必须记在11月，那就得先找财务总账岗提“临时开账申请”。\n\n李明 10:20\n改到今天就能确认成功了！学到了谢谢！`;
        });

        $('#btnClearRawChat').addEventListener('click', () => {
            $('#rawChatInput').value = '';
            $('#ingestOcrStrip').innerHTML = '';
            $('#ingestOcrStrip').classList.add('hidden');
            $('#similarAlertBox').classList.add('hidden');
        });

        $('#rawChatInput').addEventListener('keydown', (e) => {
            if (e.ctrlKey && e.key === 'Enter') {
                e.preventDefault();
                runExtractChat();
            }
        });

        $('#btnExtractChat').addEventListener('click', runExtractChat);
        $('#btnCancelMergeMode').addEventListener('click', () => {
            if (state.lastExtractedCard) {
                setIngestFormValues(state.lastExtractedCard, null);
            } else {
                $('#ingestTargetId').value = '';
                setIngestFormValues({
                    title: $('#cardTitle').value,
                    category: $('#cardCategory').value,
                    keywords: $('#cardKeywords').value,
                    rootCauseNotes: $('#cardRootCause').value,
                    standardReply: $('#cardReply').value
                }, null);
            }
        });

        $('#btnResetIngestForm').addEventListener('click', () => {
            state.ingestImages = [];
            renderAttachedImagesGrid('ingestImages', '#ingestImagesGrid');
            setIngestFormValues({ title: '', category: '', keywords: '', rootCauseNotes: '', standardReply: '' }, null);
        });

        $('#ingestForm').addEventListener('submit', handleSaveIngestForm);

        // TAB 3: 管理与汇总
        $('#manageCategoryFilter').addEventListener('change', loadManageList);
        $('#manageSortFilter').addEventListener('change', loadManageList);
        $('#manageKeywordFilter').addEventListener('input', applyManageKeywordFilter);

        $('#btnToggleSummaryBox').addEventListener('click', () => {
            $('#summaryGeneratorBox').classList.toggle('hidden');
        });
        $('#btnCloseSummaryBox').addEventListener('click', () => {
            $('#summaryGeneratorBox').classList.add('hidden');
        });
        $('#btnRunSummary').addEventListener('click', runAiSummary);
        $('#btnCopySummary').addEventListener('click', async () => {
            const val = $('#summaryOutputText').value.trim();
            if (!val) return showToast('暂无可复制的汇总内容', 'error');
            await copyToClipboard(val);
            showToast('✓ 已复制 Markdown 汇总报告', 'success');
        });

        $('#importJsonFileInput').addEventListener('change', async (e) => {
            const file = e.target.files[0];
            if (!file) return;
            try {
                const text = await file.text();
                const arr = JSON.parse(text);
                const res = await apiJson('/api/knowledge/import/json', {
                    method: 'POST',
                    body: JSON.stringify(arr)
                });
                showToast(`✓ 成功导入 ${res.imported} 条知识卡`, 'success');
                loadStatsAndCategories();
                loadManageList();
            } catch (err) {
                showToast(`导入失败：${err.message}`, 'error');
            } finally {
                e.target.value = '';
            }
        });

        // 编辑卡片弹窗
        const closeEdit = () => $('#editCardModal').classList.add('hidden');
        $('#btnCloseEditModal').addEventListener('click', closeEdit);
        $('#btnCancelEditModal').addEventListener('click', closeEdit);

        $('#editCardForm').addEventListener('submit', async (e) => {
            e.preventDefault();
            const id = $('#editCardId').value;
            const payload = {
                title: $('#editCardTitle').value.trim(),
                category: $('#editCardCategory').value.trim() || '通用问题',
                keywords: $('#editCardKeywords').value.trim(),
                rootCauseNotes: $('#editCardRootCause').value.trim(),
                standardReply: $('#editCardReply').value.trim(),
                sourceRawText: '',
                images: state.editImages.map(i => ({ fileName: i.fileName, caption: i.caption || '' }))
            };
            try {
                await apiJson(`/api/knowledge/${id}`, {
                    method: 'PUT',
                    body: JSON.stringify(payload)
                });
                closeEdit();
                showToast('✓ 知识卡已更新', 'success');
                loadStatsAndCategories();
                if (state.activeTab === 'search') runInstantSearch();
                if (state.activeTab === 'manage') loadManageList();
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        $('#btnDeleteCardInModal').addEventListener('click', async () => {
            const id = $('#editCardId').value;
            if (!confirm('确定要删除这张运维知识卡吗？')) return;
            try {
                await apiJson(`/api/knowledge/${id}`, { method: 'DELETE' });
                closeEdit();
                showToast('已删除知识卡', 'info');
                loadStatsAndCategories();
                if (state.activeTab === 'search') runInstantSearch();
                if (state.activeTab === 'manage') loadManageList();
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        // 设置弹窗
        const closeSettings = () => $('#settingsModal').classList.add('hidden');
        $('#btnAiBotPill').addEventListener('click', openSettingsModal);
        $('#btnOpenSettings').addEventListener('click', openSettingsModal);
        $('#btnCloseSettings').addEventListener('click', closeSettings);
        $('#btnCancelSettings').addEventListener('click', closeSettings);

        $('#btnTestApiConn').addEventListener('click', async () => {
            const box = $('#testConnResultBox');
            const btn = $('#btnTestApiConn');
            btn.disabled = true;
            btn.textContent = '⏳ 测试中...';
            box.className = 'test-result-box';
            box.textContent = '正在连接 DeepSeek API...';

            try {
                const res = await apiJson('/api/settings/test', {
                    method: 'POST',
                    body: JSON.stringify({
                        apiKey: $('#settingApiKey').value.trim(),
                        baseUrl: $('#settingBaseUrl').value.trim(),
                        modelName: $('#settingModelName').value.trim()
                    })
                });
                box.className = `test-result-box ${res.success ? 'ok' : 'err'}`;
                box.textContent = `${res.message}${res.elapsedMs ? ` (${res.elapsedMs} ms)` : ''}`;
            } catch (err) {
                box.className = 'test-result-box err';
                box.textContent = err.message;
            } finally {
                btn.disabled = false;
                btn.textContent = '🔌 测试连通性';
            }
        });

        $('#btnReconnectAiBot').addEventListener('click', async () => {
            try {
                await apiJson('/api/aibot/reconnect', { method: 'POST' });
                showToast('已触发重新连接企微长连接网关，请稍候...', 'info');
                setTimeout(loadAiBotStatusAndConfig, 2000);
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        $('#btnClearAiBot').addEventListener('click', async () => {
            if (!confirm('确定要删除当前的企微智能机器人 Bot ID 和 Secret 并断开长连接吗？')) return;
            try {
                await apiJson('/api/aibot/config', { method: 'DELETE' });
                showToast('✓ 已删除企微智能机器人配置并断开连接', 'info');
                setTimeout(loadAiBotStatusAndConfig, 800);
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        $('#btnSaveSettings').addEventListener('click', async () => {
            try {
                await Promise.all([
                    apiJson('/api/settings', {
                        method: 'PUT',
                        body: JSON.stringify({
                            apiKey: $('#settingApiKey').value.trim(),
                            baseUrl: $('#settingBaseUrl').value.trim(),
                            modelName: $('#settingModelName').value.trim(),
                            replyTone: $('#settingReplyTone').value.trim()
                        })
                    }),
                    apiJson('/api/aibot/config', {
                        method: 'PUT',
                        body: JSON.stringify({
                            enabled: $('#settingAiBotEnabled').checked,
                            botId: $('#settingAiBotId').value.trim(),
                            secret: $('#settingAiBotSecret').value.trim()
                        })
                    })
                ]);
                await Promise.all([loadSettingsStatus(), loadAiBotStatusAndConfig()]);
                closeSettings();
                showToast('✓ 配置已保存，企微长连接将自动重连生效', 'success');
                setTimeout(loadAiBotStatusAndConfig, 1500);
                setTimeout(loadAiBotStatusAndConfig, 3500);
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        // 企微群机器人管理（添加/设为默认/删除）
        $('#btnAddWeComBot').addEventListener('click', async () => {
            const name = $('#newBotName').value.trim();
            const webhookUrl = $('#newBotWebhook').value.trim();
            if (!name || !webhookUrl) {
                showToast('请填写群名称和 Webhook 地址或 Key', 'error');
                return;
            }
            try {
                await apiJson('/api/wecom/bots', {
                    method: 'POST',
                    body: JSON.stringify({ name, webhookUrl, isDefault: state.weComBots.length === 0 })
                });
                $('#newBotName').value = '';
                $('#newBotWebhook').value = '';
                await loadWeComBots();
                showToast('✓ 已添加企业微信群机器人', 'success');
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        $('#settingsBotList').addEventListener('click', async (e) => {
            const defBtn = e.target.closest('.btn-bot-default');
            if (defBtn) {
                await apiJson(`/api/wecom/bots/${defBtn.dataset.id}/default`, { method: 'POST' });
                await loadWeComBots();
                showToast('✓ 已设为默认发送群', 'success');
                return;
            }
            const delBtn = e.target.closest('.btn-bot-del');
            if (delBtn) {
                if (!confirm('确定移除该企业微信群机器人配置吗？')) return;
                await apiJson(`/api/wecom/bots/${delBtn.dataset.id}`, { method: 'DELETE' });
                await loadWeComBots();
                showToast('已移除机器人配置', 'info');
            }
        });

        // 知识卡片发送企微群确认弹窗
        const closeWeComModal = () => $('#wecomSendModal').classList.add('hidden');
        $('#btnCloseWeComModal').addEventListener('click', closeWeComModal);
        $('#btnCancelWeComModal').addEventListener('click', closeWeComModal);

        $('#btnConfirmWeComSend').addEventListener('click', async () => {
            const botId = Number($('#modalWeComBotSelect').value);
            const content = $('#modalWeComContent').value.trim();
            const msgType = $('#modalWeComMsgType').value;
            const mentionTargets = $('#modalWeComMentionTargets').value.trim();
            const mentionAll = $('#modalWeComMentionAll').checked;
            const knowledgeId = Number($('#wecomSendKnowledgeId').value) || null;

            if (!botId || !content) {
                showToast('请选择目标群并确认发送内容', 'error');
                return;
            }

            const btn = $('#btnConfirmWeComSend');
            btn.disabled = true;
            btn.textContent = '⏳ 发送中...';

            try {
                const imageFileNames = $$('.modal-wecom-img-check:checked').map(el => el.value);
                const res = await apiJson('/api/wecom/send', {
                    method: 'POST',
                    body: JSON.stringify({
                        botId,
                        content,
                        msgType,
                        mentionAll,
                        mentionTargets,
                        knowledgeItemId: knowledgeId,
                        imageFileNames
                    })
                });
                if (knowledgeId && res.newUseCount !== null && res.newUseCount !== undefined) {
                    const badge = document.getElementById(`use-badge-${knowledgeId}`);
                    if (badge) badge.textContent = `复用 ${res.newUseCount} 次`;
                }
                closeWeComModal();
                showToast(`✓ ${res.message}`, 'success');
                loadStatsAndCategories();
            } catch (err) {
                showToast(err.message, 'error');
            } finally {
                btn.disabled = false;
                btn.textContent = '📢 确认发送到企微群';
            }
        });
    }

    // 初始化启动
    document.addEventListener('DOMContentLoaded', async () => {
        bindEvents();
        await Promise.all([
            loadAppProfile(),
            loadSettingsStatus(),
            loadWeComBots(),
            loadAiBotStatusAndConfig(),
            loadStatsAndCategories(),
            runInstantSearch()
        ]);
        setInterval(loadAiBotStatusAndConfig, 15000);
    });
})();
