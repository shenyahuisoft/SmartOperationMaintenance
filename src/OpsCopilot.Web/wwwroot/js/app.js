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
        aiRefImages: [],
        dataSources: [],
        playbooks: [],
        pbEditSteps: [],
        agentCurrentSteps: [],
        agentHistoryRuns: [],
        historySelectedIds: new Set(),
        kbRefTarget: null,
        kbRefResults: [],
        kbRefTimer: null,
        agentRunId: null,
        agentAbortController: null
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

    async function consumeSseStream(url, bodyObj, onEvent, signal = null) {
        const resp = await fetch(resolveAppUrl(url), {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(bodyObj),
            signal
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
     * @param {'search'|'ingest'|'agent'} targetMode
     */
    async function processOcrImageFile(imageFile, targetMode) {
        const strip = targetMode === 'search'
            ? $('#searchOcrStrip')
            : targetMode === 'agent' ? $('#agentOcrStrip') : $('#ingestOcrStrip');
        const textarea = targetMode === 'search'
            ? $('#searchInput')
            : targetMode === 'agent' ? $('#agentQuestionInput') : $('#rawChatInput');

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
            } else if (targetMode === 'agent') {
                const cur = textarea.value.trim();
                textarea.value = cur ? `${cur}\n\n【截图识别内容】：\n${extracted}` : `【截图识别内容】：\n${extracted}`;
                textarea.focus();
                showToast('✓ 已离线提取截图内容，可直接点「开始智能排查」', 'success');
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
        } else if (tabName === 'agent') {
            loadDataSources();
            loadPlaybooks();
            loadAgentRunsHistory();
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
            renderAgentSystemDatalist();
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

        // 全局快捷键 Alt+1/2/3/4
        document.addEventListener('keydown', (e) => {
            if (e.altKey && e.key === '1') { e.preventDefault(); switchTab('search'); $('#searchInput').focus(); }
            if (e.altKey && e.key === '2') { e.preventDefault(); switchTab('ingest'); $('#rawChatInput').focus(); }
            if (e.altKey && e.key === '3') { e.preventDefault(); switchTab('manage'); }
            if (e.altKey && e.key === '4') { e.preventDefault(); switchTab('agent'); $('#agentQuestionInput').focus(); }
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

        // 绑定搜索框、聊天收录框与智能排查框的 Ctrl+V 截图粘贴、拖拽、选图离线 OCR
        bindImageDropAndPaste('#searchInput', '#searchDropZone', '#searchImageFileInput', 'search');
        bindImageDropAndPaste('#rawChatInput', '#ingestDropZone', '#ingestImageFileInput', 'ingest');
        bindImageDropAndPaste('#agentQuestionInput', '#agentDropZone', '#agentImageFileInput', 'agent');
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

        bindAgentEvents();
    }

    // ==================== TAB 4: 智能排查 Agent 与数据源 ====================
    async function loadDataSources() {
        try {
            state.dataSources = await apiJson('/api/datasources');
            renderDataSourceSelect();
            renderDataSourceList();
            renderAgentSystemDatalist();
        } catch (err) {
            console.error(err);
        }
    }

    function renderAgentSystemDatalist() {
        const dl = $('#agentSystemDatalist');
        if (!dl) return;
        const set = new Set();
        (state.categories || []).forEach(c => { if (c) set.add(c); });
        (state.dataSources || []).forEach(ds => { if (ds.name) set.add(ds.name); });
        dl.innerHTML = Array.from(set).map(s => `<option value="${escapeHtml(s)}"></option>`).join('');
    }

    function renderDataSourceSelect() {
        const sel = $('#agentDataSourceSelect');
        if (!sel) return;
        const prev = sel.value;
        if (state.dataSources.length === 0) {
            sel.innerHTML = '<option value="">请先配置业务数据源</option>';
            return;
        }
        sel.innerHTML = '<option value="">-- 请选择业务数据库（必选） --</option>' +
            state.dataSources.map(ds =>
                `<option value="${ds.id}">[${escapeHtml(ds.environment)}] ${escapeHtml(ds.name)}${ds.database ? ' · ' + escapeHtml(ds.database) : ''}</option>`
            ).join('');
        if (prev && state.dataSources.some(d => String(d.id) === prev)) {
            sel.value = prev;
        } else {
            sel.value = '';
        }
    }

    function renderDataSourceList() {
        const box = $('#dataSourceList');
        if (!box) return;
        if (state.dataSources.length === 0) {
            box.innerHTML = '<div class="empty-state" style="padding:18px;">暂未配置业务数据源，请在下方填写 SQL Server 只读连接串。</div>';
            return;
        }
        box.innerHTML = state.dataSources.map(ds => `
            <div class="ds-item">
                <div class="ds-item-info">
                    <div class="ds-item-title">
                        <span>${escapeHtml(ds.name)}</span>
                        <span class="badge badge-cat">${escapeHtml(ds.environment)}</span>
                        ${ds.isDefault ? '<span class="badge badge-ok">默认</span>' : ''}
                    </div>
                    <div class="ds-item-meta">${escapeHtml(ds.server || '-')} / ${escapeHtml(ds.database || '-')} · 账号：${escapeHtml(ds.userId || '-')}${ds.allowedLinkedServers ? ` · 跨库白名单：${escapeHtml(ds.allowedLinkedServers)}` : ''}</div>
                    ${ds.description ? `<div class="ds-item-meta" style="white-space:pre-wrap;">${escapeHtml(ds.description)}</div>` : ''}
                </div>
                <div class="ds-item-actions">
                    <button type="button" class="btn btn-outline btn-sm btn-ds-test" data-id="${ds.id}">测试</button>
                    <button type="button" class="btn btn-outline btn-sm btn-ds-edit" data-id="${ds.id}">编辑</button>
                    <button type="button" class="btn btn-danger-ghost btn-sm btn-ds-del" data-id="${ds.id}">删除</button>
                </div>
            </div>
        `).join('');
    }

    function resetDataSourceForm() {
        $('#dsEditId').value = '';
        $('#dsFormTitle').textContent = '添加业务数据源';
        $('#dsName').value = '';
        $('#dsEnv').value = '生产';
        $('#dsConnStr').value = '';
        $('#dsLinkedServers').value = '';
        $('#dsDesc').value = '';
        $('#dsIsDefault').checked = state.dataSources.length === 0;
        $('#btnCancelDsEdit').classList.add('hidden');
        $('#dsTestResultBox').className = 'test-result-box hidden';
    }

    function setAgentStatus(dotClass, text) {
        $('#agentRunDot').className = `agent-dot ${dotClass}`;
        $('#agentRunStatusText').textContent = text;
    }

    function renderAgentTableHtml(display) {
        const cols = display.columns || [];
        const rows = display.rows || [];
        if (cols.length === 0) return '<div class="agent-step-summary" style="margin-top:6px;">无返回列</div>';
        const ths = cols.map(c => `<th title="${escapeHtml(c)}">${escapeHtml(c)}</th>`).join('');
        const trs = rows.slice(0, 100).map(r =>
            `<tr>${r.map(v => `<td title="${escapeHtml(v ?? 'NULL')}">${v === null || v === undefined ? '<span style="color:#94a3b8;">NULL</span>' : escapeHtml(v)}</td>`).join('')}</tr>`
        ).join('');
        const tip = rows.length > 100 ? `<div class="agent-step-summary" style="padding:6px 8px;">仅展示前 100 行（共 ${rows.length} 行）</div>` : '';
        return `<div class="agent-table-wrap"><table class="agent-table"><thead><tr>${ths}</tr></thead><tbody>${trs}</tbody></table>${tip}</div>`;
    }

    function renderToolDisplayHtml(display) {
        if (!display) return '';
        if (display.kind === 'table') return renderAgentTableHtml(display);
        if (display.kind === 'code') return `<pre class="agent-code-pre">${escapeHtml(display.text || '')}</pre>`;
        if (display.kind === 'cards' && Array.isArray(display.items)) {
            return `<div class="refs-chips" style="margin-top:6px;">${display.items.map(it =>
                `<span class="ref-chip">[${escapeHtml(it.category)}] ${escapeHtml(it.title)}</span>`).join('')}</div>`;
        }
        return '';
    }

    function appendAgentUserNote(content) {
        const tl = $('#agentTimeline');
        tl.classList.remove('hidden');
        const div = document.createElement('div');
        div.className = 'agent-step user-note';
        div.innerHTML = `<div class="agent-step-title">👤 补充条件</div><div style="margin-top:4px;white-space:pre-wrap;">${escapeHtml(content)}</div>`;
        tl.appendChild(div);
        div.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
    }

    function appendAgentThought(step, content) {
        const tl = $('#agentTimeline');
        tl.classList.remove('hidden');
        const div = document.createElement('div');
        div.className = 'agent-step thought';
        div.innerHTML = `<div class="agent-step-title">💭 第 ${step} 步思路</div><div style="margin-top:4px;white-space:pre-wrap;">${escapeHtml(content)}</div>`;
        tl.appendChild(div);
        div.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
    }

    function ensureStepCard(stepId, title, args) {
        const tl = $('#agentTimeline');
        tl.classList.remove('hidden');
        const domId = `agent-step-${stepId}`;
        let el = document.getElementById(domId);
        if (!el) {
            el = document.createElement('div');
            el.id = domId;
            el.className = 'agent-step';
            el.innerHTML = `
                <div class="agent-step-head">
                    <div class="agent-step-title">
                        <span class="agent-step-badge" data-role="badge">执行中</span>
                        <span data-role="title">${escapeHtml(title)}</span>
                    </div>
                    <div style="display:flex;align-items:center;">
                        <span class="agent-step-summary" data-role="summary">步骤 ${escapeHtml(stepId)}</span>
                        <span class="agent-step-ops hidden" data-role="ops">
                            <button type="button" class="step-icon-btn btn-rerun-agent-step hidden" title="重新执行此步骤 SQL">🔄 重跑</button>
                            <button type="button" class="step-icon-btn btn-edit-agent-step" title="修改此步骤">✏️</button>
                            <button type="button" class="step-icon-btn del btn-del-agent-step" title="删除此步骤">🗑️</button>
                        </span>
                    </div>
                </div>
                ${args ? `<div class="agent-step-args" data-role="args">${escapeHtml(args)}</div>` : '<div class="agent-step-args hidden" data-role="args"></div>'}
                <div data-role="confirm"></div>
                <div data-role="result"></div>
            `;
            tl.appendChild(el);
            el.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
        }
        return el;
    }

    function showSqlConfirmInStep(stepId, sql, purpose) {
        const el = ensureStepCard(stepId, '执行 SQL', '');
        el.classList.add('confirm-pending');
        const badge = el.querySelector('[data-role="badge"]');
        badge.className = 'agent-step-badge wait';
        badge.textContent = '待人工确认';

        const box = el.querySelector('[data-role="confirm"]');
        box.innerHTML = `
            <div class="agent-confirm-box">
                <div class="agent-confirm-purpose">⚠️ 排查目的：${escapeHtml(purpose || '查询取证')}</div>
                <textarea class="agent-sql-editor" rows="5">${escapeHtml(sql)}</textarea>
                <div class="agent-confirm-actions">
                    <button type="button" class="btn btn-primary btn-sm" data-action="approve">▶ 确认执行只读 SQL</button>
                    <input type="text" class="agent-confirm-reason" placeholder="跳过原因（可选，将反馈给 Agent 换思路）" />
                    <button type="button" class="btn btn-ghost btn-sm" data-action="reject">跳过</button>
                </div>
            </div>
        `;

        const approveBtn = box.querySelector('[data-action="approve"]');
        const rejectBtn = box.querySelector('[data-action="reject"]');
        const sqlEditor = box.querySelector('.agent-sql-editor');
        const reasonInput = box.querySelector('.agent-confirm-reason');

        const submit = async (approve) => {
            approveBtn.disabled = true;
            rejectBtn.disabled = true;
            try {
                await apiJson(`/api/agent/${state.agentRunId}/confirm`, {
                    method: 'POST',
                    body: JSON.stringify({
                        stepId,
                        approve,
                        sql: approve ? sqlEditor.value : null,
                        reason: approve ? null : reasonInput.value.trim()
                    })
                });
            } catch (err) {
                showToast(err.message, 'error');
                approveBtn.disabled = false;
                rejectBtn.disabled = false;
            }
        };

        approveBtn.addEventListener('click', () => submit(true));
        rejectBtn.addEventListener('click', () => submit(false));
        setAgentStatus('waiting', '等待你确认 SQL 后继续执行...');
        el.scrollIntoView({ behavior: 'smooth', block: 'center' });
    }

    async function runAgentDiagnosis(continueOpts = null) {
        const systemName = $('#agentSystemInput').value.trim();
        if (!systemName) {
            showToast('请先输入或选择需要排查哪个系统', 'error');
            $('#agentSystemInput').focus();
            return;
        }
        const question = continueOpts?.question || $('#agentQuestionInput').value.trim();
        if (!question) {
            showToast('请先输入要排查的问题或单号', 'error');
            $('#agentQuestionInput').focus();
            return;
        }
        const dsId = Number($('#agentDataSourceSelect').value) || null;
        if (!dsId) {
            if (state.dataSources.length === 0) {
                showToast('请先点击右上角「数据源设置」添加 SQL Server 只读库', 'error');
                $('#dataSourceModal').classList.remove('hidden');
            } else {
                showToast('请先选择需要连接的业务数据库', 'error');
                $('#agentDataSourceSelect').focus();
            }
            return;
        }

        if (state.agentAbortController) {
            state.agentAbortController.abort();
        }
        state.agentAbortController = new AbortController();
        const continueFromRunId = continueOpts?.continueFromRunId || null;
        if (!continueFromRunId) {
            state.agentRunId = null;
            state.agentCurrentSteps = [];
            $('#agentTimeline').innerHTML = '';
        }

        const playbookId = Number($('#agentPlaybookSelect').value) || null;

        $('#agentTimeline').classList.remove('hidden');
        $('#agentFollowUpBar').classList.remove('hidden');
        $('#agentStepsActionBar').classList.add('hidden');
        $('#agentFinalPanel').classList.add('hidden');
        $('#agentFinalText').value = '';
        $('#btnStartAgent').disabled = true;
        $('#btnStopAgent').classList.remove('hidden');
        setAgentStatus('running', '正在连接 DeepSeek 与业务库...');

        try {
            await consumeSseStream('/api/agent/run-stream', { systemName, question, dataSourceId: dsId, playbookId, continueFromRunId }, (evt) => {
                if (evt.type === 'run') {
                    state.agentRunId = evt.runId;
                    $('#agentStepsActionBar').classList.remove('hidden');
                    setAgentStatus('running', `排查中 · [${evt.systemName || systemName}] · ${evt.dataSource}`);
                } else if (evt.type === 'thinking') {
                    setAgentStatus('running', `第 ${evt.step} 步：Agent 正在分析...`);
                } else if (evt.type === 'thought') {
                    appendAgentThought(evt.step, evt.content);
                } else if (evt.type === 'user_note') {
                    appendAgentUserNote(evt.content);
                } else if (evt.type === 'tool_call') {
                    ensureStepCard(evt.stepId, evt.title || evt.tool, evt.args);
                } else if (evt.type === 'confirm_required') {
                    showSqlConfirmInStep(evt.stepId, evt.sql, evt.purpose);
                } else if (evt.type === 'confirm_resolved') {
                    const el = document.getElementById(`agent-step-${evt.stepId}`);
                    if (el) {
                        el.classList.remove('confirm-pending');
                        const badge = el.querySelector('[data-role="badge"]');
                        if (badge) {
                            badge.className = 'agent-step-badge';
                            badge.textContent = evt.approved ? '执行 SQL 中...' : '已跳过';
                        }
                        const box = el.querySelector('[data-role="confirm"]');
                        if (box) box.innerHTML = '';
                    }
                    if (evt.approved) setAgentStatus('running', '正在执行只读 SQL...');
                } else if (evt.type === 'tool_result') {
                    const el = ensureStepCard(evt.stepId, evt.tool, '');
                    el.classList.remove('confirm-pending');
                    const badge = el.querySelector('[data-role="badge"]');
                    badge.className = `agent-step-badge ${evt.ok ? 'ok' : 'err'}`;
                    badge.textContent = evt.ok ? '完成' : '未通过/失败';
                    el.querySelector('[data-role="summary"]').textContent = evt.summary || '';

                    if (evt.stepDbId) {
                        el.dataset.stepDbId = String(evt.stepDbId);
                        el.querySelector('[data-role="ops"]')?.classList.remove('hidden');
                        if (evt.sql) el.querySelector('.btn-rerun-agent-step')?.classList.remove('hidden');
                        state.agentCurrentSteps.push({
                            id: evt.stepDbId,
                            stepId: evt.stepId,
                            toolName: evt.tool,
                            summary: evt.summary || '',
                            sqlText: evt.sql || '',
                            arguments: el.querySelector('[data-role="args"]')?.textContent || '',
                            ok: !!evt.ok
                        });
                    }

                    const resBox = el.querySelector('[data-role="result"]');
                    const sqlHtml = evt.sql ? `<pre class="agent-code-pre">${escapeHtml(evt.sql)}</pre>` : '';
                    const dispHtml = renderToolDisplayHtml(evt.display);
                    if (sqlHtml || dispHtml) {
                        resBox.innerHTML = `<details class="agent-step-body" ${evt.tool === 'execute_sql' && evt.ok ? 'open' : ''}><summary>查看结果详情</summary>${sqlHtml}${dispHtml}</details>`;
                    }
                } else if (evt.type === 'final') {
                    $('#agentFinalPanel').classList.remove('hidden');
                    $('#agentFinalText').value = evt.content || '';
                    $('#agentFinalMeta').textContent = `Run ID: ${state.agentRunId || '-'}`;
                    setAgentStatus('done', '排查完成');
                } else if (evt.type === 'error') {
                    setAgentStatus('error', `排查出错：${evt.message}`);
                    showToast(evt.message, 'error');
                } else if (evt.type === 'done') {
                    if ($('#agentRunDot').classList.contains('running')) {
                        setAgentStatus('done', '排查结束');
                    }
                }
            }, state.agentAbortController.signal);
        } catch (err) {
            if (err.name === 'AbortError') {
                setAgentStatus('idle', '已手动停止排查');
            } else {
                setAgentStatus('error', err.message);
                showToast(err.message, 'error');
            }
        } finally {
            state.agentAbortController = null;
            $('#btnStartAgent').disabled = false;
            $('#btnStopAgent').classList.add('hidden');
            loadAgentRunsHistory();
        }
    }

    function bindAgentEvents() {
        $('#btnStartAgent').addEventListener('click', () => runAgentDiagnosis());
        $('#agentQuestionInput').addEventListener('keydown', (e) => {
            if (e.ctrlKey && e.key === 'Enter') {
                e.preventDefault();
                runAgentDiagnosis();
            }
        });
        $('#btnStopAgent').addEventListener('click', () => {
            if (state.agentAbortController) state.agentAbortController.abort();
        });
        $('#btnClearAgent').addEventListener('click', () => {
            state.agentRunId = null;
            state.agentCurrentSteps = [];
            $('#agentTimeline').innerHTML = '';
            $('#agentTimeline').classList.add('hidden');
            $('#agentFollowUpBar').classList.add('hidden');
            $('#agentStepsActionBar').classList.add('hidden');
            $('#agentFinalPanel').classList.add('hidden');
            $('#agentHistorySelect').value = '';
            setAgentStatus('idle', '已清空方案（保留原问题，可直接重新排查或微调后重跑）');
        });

        const sendFollowUp = async () => {
            const msg = $('#agentFollowUpInput').value.trim();
            if (!msg) return showToast('请输入需要补充的条件或引导', 'error');
            $('#agentFollowUpInput').value = '';

            if (state.agentAbortController && state.agentRunId) {
                try {
                    await apiJson(`/api/agent/${encodeURIComponent(state.agentRunId)}/message`, {
                        method: 'POST',
                        body: JSON.stringify({ message: msg })
                    });
                    showToast('✓ 已发送补充条件给 Agent，将在下一步生效', 'success');
                } catch (err) {
                    showToast(err.message, 'error');
                }
            } else if (state.agentRunId) {
                appendAgentUserNote(msg);
                await runAgentDiagnosis({ question: msg, continueFromRunId: state.agentRunId });
            } else {
                showToast('请先开始一次排查', 'error');
            }
        };
        $('#btnSendFollowUp').addEventListener('click', sendFollowUp);
        $('#agentFollowUpInput').addEventListener('keydown', (e) => {
            if (e.key === 'Enter') {
                e.preventDefault();
                sendFollowUp();
            }
        });
        $('#btnPasteAgentQuestion').addEventListener('click', async () => {
            try {
                if (navigator.clipboard && navigator.clipboard.read) {
                    const items = await navigator.clipboard.read();
                    let handledImage = false;
                    for (const item of items) {
                        const imgType = item.types.find(t => t.startsWith('image/'));
                        if (imgType) {
                            const blob = await item.getType(imgType);
                            processOcrImageFile(blob, 'agent');
                            handledImage = true;
                        }
                    }
                    if (handledImage) return;
                }
                const text = await navigator.clipboard.readText();
                if (text) {
                    const cur = $('#agentQuestionInput').value.trim();
                    $('#agentQuestionInput').value = cur ? `${cur}\n${text}` : text;
                }
            } catch {
                $('#agentQuestionInput').focus();
                showToast('请在输入框内按 Ctrl + V 粘贴文字或截图', 'info');
            }
        });

        $('#btnCopyAgentFinal').addEventListener('click', async () => {
            const text = $('#agentFinalText').value.trim();
            if (!text) return;
            await copyToClipboard(text);
            showToast('✓ 已复制排查报告', 'success');
        });

        $('#btnSaveAgentToKb').addEventListener('click', () => {
            const sys = $('#agentSystemInput').value.trim();
            const q = $('#agentQuestionInput').value.trim();
            const report = $('#agentFinalText').value.trim();
            switchTab('ingest');
            $('#rawChatInput').value = `${sys ? `【所属系统】${sys}\n` : ''}【排查问题】\n${q}\n\n【Agent 排查报告】\n${report}`;
            if (sys) $('#cardCategory').value = sys;
            showToast('已填入随手收录原文区，可点「AI 自动提炼成知识卡」生成标准卡片', 'info');
        });

        // 数据源管理弹窗
        const closeDs = () => $('#dataSourceModal').classList.add('hidden');
        $('#btnOpenDataSources').addEventListener('click', async () => {
            await loadDataSources();
            resetDataSourceForm();
            $('#dataSourceModal').classList.remove('hidden');
        });
        $('#btnCloseDsModal').addEventListener('click', closeDs);
        $('#btnCloseDsFooter').addEventListener('click', closeDs);
        $('#btnCancelDsEdit').addEventListener('click', resetDataSourceForm);

        $('#btnTestDsConn').addEventListener('click', async () => {
            const box = $('#dsTestResultBox');
            box.className = 'test-result-box';
            box.textContent = '正在测试 SQL Server 连接与权限...';
            try {
                const editId = $('#dsEditId').value;
                const res = await apiJson('/api/datasources/test', {
                    method: 'POST',
                    body: JSON.stringify({
                        id: editId ? Number(editId) : null,
                        connectionString: $('#dsConnStr').value.trim()
                    })
                });
                box.className = `test-result-box ${res.success ? 'ok' : 'err'}`;
                box.textContent = `${res.message} (${res.elapsedMs} ms)`;
            } catch (err) {
                box.className = 'test-result-box err';
                box.textContent = err.message;
            }
        });

        $('#btnSaveDs').addEventListener('click', async () => {
            const editId = $('#dsEditId').value;
            const payload = {
                name: $('#dsName').value.trim(),
                environment: $('#dsEnv').value,
                connectionString: $('#dsConnStr').value.trim(),
                allowedLinkedServers: $('#dsLinkedServers').value.trim(),
                description: $('#dsDesc').value.trim(),
                isDefault: $('#dsIsDefault').checked
            };
            if (!payload.name) return showToast('请填写数据源名称', 'error');
            if (!editId && !payload.connectionString) return showToast('请填写 SQL Server 连接字符串', 'error');

            try {
                if (editId) {
                    await apiJson(`/api/datasources/${editId}`, { method: 'PUT', body: JSON.stringify(payload) });
                    showToast('✓ 数据源已更新', 'success');
                } else {
                    await apiJson('/api/datasources', { method: 'POST', body: JSON.stringify(payload) });
                    showToast('✓ 数据源已添加', 'success');
                }
                await loadDataSources();
                resetDataSourceForm();
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        $('#dataSourceList').addEventListener('click', async (e) => {
            const testBtn = e.target.closest('.btn-ds-test');
            if (testBtn) {
                const box = $('#dsTestResultBox');
                box.className = 'test-result-box';
                box.textContent = '正在测试连接...';
                try {
                    const res = await apiJson('/api/datasources/test', {
                        method: 'POST',
                        body: JSON.stringify({ id: Number(testBtn.dataset.id), connectionString: '' })
                    });
                    box.className = `test-result-box ${res.success ? 'ok' : 'err'}`;
                    box.textContent = `${res.message} (${res.elapsedMs} ms)`;
                } catch (err) {
                    box.className = 'test-result-box err';
                    box.textContent = err.message;
                }
                return;
            }
            const editBtn = e.target.closest('.btn-ds-edit');
            if (editBtn) {
                const ds = state.dataSources.find(d => String(d.id) === editBtn.dataset.id);
                if (!ds) return;
                $('#dsEditId').value = ds.id;
                $('#dsFormTitle').textContent = `编辑数据源：${ds.name}`;
                $('#dsName').value = ds.name;
                $('#dsEnv').value = ds.environment;
                $('#dsConnStr').value = '';
                $('#dsLinkedServers').value = ds.allowedLinkedServers || '';
                $('#dsDesc').value = ds.description || '';
                $('#dsIsDefault').checked = ds.isDefault;
                $('#btnCancelDsEdit').classList.remove('hidden');
                return;
            }
            const delBtn = e.target.closest('.btn-ds-del');
            if (delBtn) {
                if (!confirm('确定删除该数据源配置吗？')) return;
                await apiJson(`/api/datasources/${delBtn.dataset.id}`, { method: 'DELETE' });
                await loadDataSources();
                resetDataSourceForm();
                showToast('已删除数据源', 'info');
            }
        });

        bindPlaybookAndStepEvents();
    }

    // ==================== 排查步骤增删改 & 历史记录 & 标准剧本 ====================
    async function loadAgentRunsHistory() {
        try {
            state.agentHistoryRuns = await apiJson('/api/agent/runs?limit=100');
            const sel = $('#agentHistorySelect');
            if (sel) {
                const prev = sel.value;
                sel.innerHTML = '<option value="">🕘 历史排查记录...</option>' +
                    state.agentHistoryRuns.slice(0, 30).map(r => {
                        const q = r.question.length > 18 ? r.question.slice(0, 18) + '…' : r.question;
                        return `<option value="${escapeHtml(r.id)}">${escapeHtml(r.createdAt.slice(5, 16))} · ${escapeHtml(q)} (${r.stepCount}步)</option>`;
                    }).join('');
                if (prev && state.agentHistoryRuns.some(r => r.id === prev)) sel.value = prev;
            }
            if (!$('#agentHistoryModal').classList.contains('hidden')) {
                renderHistoryManagerList();
            }
        } catch (err) {
            console.error(err);
        }
    }

    function getFilteredHistoryRuns() {
        const kw = ($('#historySearchInput')?.value || '').trim().toLowerCase();
        const st = $('#historyStatusFilter')?.value || '';
        return (state.agentHistoryRuns || []).filter(r => {
            if (st && r.status !== st) return false;
            if (kw) {
                const hay = `${r.question} ${r.id} ${r.createdAt}`.toLowerCase();
                if (!hay.includes(kw)) return false;
            }
            return true;
        });
    }

    function updateHistoryBatchUi(filtered) {
        const selectedInView = filtered.filter(r => state.historySelectedIds.has(r.id)).length;
        $('#historySelectedCount').textContent = String(state.historySelectedIds.size);
        const selectAllEl = $('#historySelectAll');
        if (selectAllEl) {
            selectAllEl.checked = filtered.length > 0 && selectedInView === filtered.length;
        }
    }

    function renderHistoryManagerList() {
        const box = $('#historyManagerList');
        if (!box) return;
        const filtered = getFilteredHistoryRuns();
        updateHistoryBatchUi(filtered);

        if (filtered.length === 0) {
            box.innerHTML = '<div class="empty-state" style="padding:28px;">没有符合条件的历史排查记录</div>';
            return;
        }

        const statusBadge = (s) => {
            if (s === 'done') return '<span class="badge badge-ok">已完成</span>';
            if (s === 'error') return '<span class="badge" style="background:#fef2f2;color:#dc2626;">出错</span>';
            if (s === 'cancelled') return '<span class="badge badge-cat">已取消</span>';
            return '<span class="badge" style="background:#fef3c7;color:#b45309;">未结束</span>';
        };

        box.innerHTML = filtered.map(r => `
            <div class="history-mgr-item" data-run-id="${escapeHtml(r.id)}">
                <div class="history-mgr-left">
                    <input type="checkbox" class="history-item-check" value="${escapeHtml(r.id)}" ${state.historySelectedIds.has(r.id) ? 'checked' : ''} style="margin-top:4px;cursor:pointer;" />
                    <div style="min-width:0;flex:1;">
                        <div class="history-mgr-title">${escapeHtml(r.question)}</div>
                        <div class="history-mgr-meta">
                            ${statusBadge(r.status)}
                            <span>${escapeHtml(r.createdAt)}</span>
                            <span>${r.stepCount} 个步骤</span>
                            <span>ID: ${escapeHtml(r.id)}</span>
                        </div>
                    </div>
                </div>
                <div class="ds-item-actions" style="flex-shrink:0;">
                    <button type="button" class="btn btn-outline btn-sm btn-hist-load" data-id="${escapeHtml(r.id)}">加载查看</button>
                    <button type="button" class="btn btn-danger-ghost btn-sm btn-hist-del" data-id="${escapeHtml(r.id)}">删除</button>
                </div>
            </div>
        `).join('');
    }

    function renderPersistedStepCard(s) {
        const el = ensureStepCard(s.stepId, s.toolName, s.arguments);
        el.dataset.stepDbId = String(s.id);
        const badge = el.querySelector('[data-role="badge"]');
        badge.className = `agent-step-badge ${s.ok ? 'ok' : 'err'}`;
        badge.textContent = s.ok ? '完成' : '未通过/失败';
        el.querySelector('[data-role="summary"]').textContent = s.summary || '';
        el.querySelector('[data-role="ops"]')?.classList.remove('hidden');
        el.querySelector('.btn-rerun-agent-step')?.classList.toggle('hidden', !s.sqlText);

        const resBox = el.querySelector('[data-role="result"]');
        if (s.sqlText) {
            resBox.innerHTML = `<details class="agent-step-body" open><summary>关联 SQL</summary><pre class="agent-code-pre">${escapeHtml(s.sqlText)}</pre></details>`;
        } else {
            resBox.innerHTML = '';
        }
    }

    async function loadAgentRunDetail(runId) {
        if (!runId) return;
        try {
            const detail = await apiJson(`/api/agent/runs/${encodeURIComponent(runId)}`);
            state.agentRunId = detail.id;
            state.agentCurrentSteps = detail.steps || [];

            $('#agentQuestionInput').value = detail.question || '';
            if (detail.dataSourceId) $('#agentDataSourceSelect').value = String(detail.dataSourceId);

            $('#agentTimeline').innerHTML = '';
            $('#agentTimeline').classList.remove('hidden');
            $('#agentFollowUpBar').classList.remove('hidden');
            $('#agentStepsActionBar').classList.remove('hidden');
            for (const st of state.agentCurrentSteps) {
                renderPersistedStepCard(st);
            }

            if (detail.finalAnswer) {
                $('#agentFinalPanel').classList.remove('hidden');
                $('#agentFinalText').value = detail.finalAnswer;
                $('#agentFinalMeta').textContent = `Run ID: ${detail.id} · ${detail.createdAt}`;
            } else {
                $('#agentFinalPanel').classList.add('hidden');
            }
            setAgentStatus('done', `已加载历史记录（共 ${state.agentCurrentSteps.length} 步，可新增/修改/删除步骤）`);
        } catch (err) {
            showToast(err.message, 'error');
        }
    }

    function openStepEditModal(stepObj = null) {
        $('#editStepDbId').value = stepObj ? String(stepObj.id) : '';
        $('#agentStepModalTitle').textContent = stepObj ? '修改排查步骤' : '手动添加排查步骤';
        $('#editStepToolName').value = stepObj ? stepObj.toolName : 'manual';
        $('#editStepSummary').value = stepObj ? stepObj.summary : '';
        $('#editStepSql').value = stepObj ? (stepObj.sqlText || '') : '';
        $('#editStepArgs').value = stepObj ? (stepObj.arguments || '') : '';
        $('#editStepOk').checked = stepObj ? !!stepObj.ok : true;
        $('#agentStepEditModal').classList.remove('hidden');
        setTimeout(() => $('#editStepSummary').focus(), 50);
    }

    async function loadPlaybooks() {
        try {
            state.playbooks = await apiJson('/api/playbooks');
            renderPlaybookSelect();
            renderPlaybookList();
        } catch (err) {
            console.error(err);
        }
    }

    function renderPlaybookSelect() {
        const sel = $('#agentPlaybookSelect');
        if (!sel) return;
        const prev = sel.value;
        const enabled = state.playbooks.filter(p => p.isEnabled);
        sel.innerHTML = '<option value="">🤖 自动匹配排查剧本</option>' +
            enabled.map(p => `<option value="${p.id}">📘 ${escapeHtml(p.title)} (${p.steps.length}步)</option>`).join('');
        if (prev && enabled.some(p => String(p.id) === prev)) sel.value = prev;
    }

    function renderPlaybookList() {
        const box = $('#playbookList');
        if (!box) return;
        if (state.playbooks.length === 0) {
            box.innerHTML = '<div class="empty-state" style="padding:16px;">暂无标准排查剧本，可在下方新建，或从一次排查结果中一键保存。</div>';
            return;
        }
        box.innerHTML = state.playbooks.map(p => `
            <div class="ds-item">
                <div class="ds-item-info">
                    <div class="ds-item-title">
                        <span>${escapeHtml(p.title)}</span>
                        <span class="badge ${p.isEnabled ? 'badge-ok' : 'badge-cat'}">${p.isEnabled ? '已启用' : '已停用'}</span>
                        <span class="badge badge-cat">${p.steps.length} 步</span>
                    </div>
                    <div class="ds-item-meta">关键词：${escapeHtml(p.keywords || '-')} · 已使用 ${p.useCount} 次</div>
                    ${p.description ? `<div class="ds-item-meta">${escapeHtml(p.description)}</div>` : ''}
                </div>
                <div class="ds-item-actions">
                    <button type="button" class="btn btn-outline btn-sm btn-pb-edit" data-id="${p.id}">编辑</button>
                    <button type="button" class="btn btn-danger-ghost btn-sm btn-pb-del" data-id="${p.id}">删除</button>
                </div>
            </div>
        `).join('');
    }

    function renderPlaybookStepsEditor() {
        const box = $('#pbStepsEditor');
        if (!box) return;
        if (state.pbEditSteps.length === 0) {
            box.innerHTML = '<div class="empty-state" style="padding:12px;">暂无步骤，点击右上角「➕ 新增一步」添加排查步骤。</div>';
            return;
        }
        box.innerHTML = state.pbEditSteps.map((st, idx) => `
            <div class="pb-step-card" data-idx="${idx}">
                <div class="pb-step-card-head">
                    <span class="pb-step-num">第 ${idx + 1} 步</span>
                    <div style="display:flex;gap:4px;">
                        <button type="button" class="step-icon-btn btn-pb-step-up" ${idx === 0 ? 'disabled' : ''} title="上移">↑</button>
                        <button type="button" class="step-icon-btn btn-pb-step-down" ${idx === state.pbEditSteps.length - 1 ? 'disabled' : ''} title="下移">↓</button>
                        <button type="button" class="step-icon-btn del btn-pb-step-del" title="删除此步">删除</button>
                    </div>
                </div>
                <input type="text" class="pb-step-title" value="${escapeHtml(st.title || '')}" placeholder="步骤标题，如：核对医生主表 b_Client 状态" />
                <div>
                    <div class="pb-step-field-label">操作说明（判断逻辑与分支条件）</div>
                    <textarea class="pb-step-inst" rows="2" placeholder="告诉 Agent 这一步查什么、查到或查不到时怎么处理">${escapeHtml(st.instruction || '')}</textarea>
                </div>
                <div>
                    <div class="pb-step-field-label">参考 SQL 模板（可选，用 {参数} 表示占位符）</div>
                    <textarea class="pb-sql-input pb-step-sql" rows="4" placeholder="SELECT TOP 20 * FROM dbo.b_Client WHERE ClientName = N'{医生姓名}'">${escapeHtml(st.sqlTemplate || '')}</textarea>
                </div>
            </div>
        `).join('');
    }

    function syncPlaybookStepsFromDom() {
        const cards = Array.from(document.querySelectorAll('#pbStepsEditor .pb-step-card'));
        state.pbEditSteps = cards.map((c, idx) => ({
            order: idx + 1,
            title: c.querySelector('.pb-step-title').value,
            instruction: c.querySelector('.pb-step-inst').value,
            sqlTemplate: c.querySelector('.pb-step-sql').value
        }));
    }

    function resetPlaybookForm() {
        $('#playbookEditId').value = '';
        $('#playbookFormTitle').textContent = '新建排查剧本';
        $('#btnCancelPlaybookEdit').classList.add('hidden');
        $('#pbTitle').value = '';
        $('#pbKeywords').value = '';
        $('#pbDesc').value = '';
        $('#pbEnabled').checked = true;
        state.pbEditSteps = [{ order: 1, title: '', instruction: '', sqlTemplate: '' }];
        renderPlaybookStepsEditor();
    }

    function bindPlaybookAndStepEvents() {
        $('#agentHistorySelect').addEventListener('change', (e) => {
            if (e.target.value) loadAgentRunDetail(e.target.value);
        });

        const clearTimelineIfMatches = (ids) => {
            if (state.agentRunId && ids.includes(state.agentRunId)) {
                state.agentRunId = null;
                state.agentCurrentSteps = [];
                $('#agentTimeline').innerHTML = '';
                $('#agentTimeline').classList.add('hidden');
                $('#agentFollowUpBar').classList.add('hidden');
                $('#agentStepsActionBar').classList.add('hidden');
                $('#agentFinalPanel').classList.add('hidden');
                $('#agentHistorySelect').value = '';
            }
        };

        const closeHistModal = () => $('#agentHistoryModal').classList.add('hidden');
        $('#btnOpenHistoryModal').addEventListener('click', async () => {
            state.historySelectedIds.clear();
            $('#historySearchInput').value = '';
            $('#historyStatusFilter').value = '';
            await loadAgentRunsHistory();
            renderHistoryManagerList();
            $('#agentHistoryModal').classList.remove('hidden');
        });
        $('#btnCloseHistoryModal').addEventListener('click', closeHistModal);
        $('#btnCloseHistoryFooter').addEventListener('click', closeHistModal);

        $('#historySearchInput').addEventListener('input', renderHistoryManagerList);
        $('#historyStatusFilter').addEventListener('change', renderHistoryManagerList);

        $('#historySelectAll').addEventListener('change', (e) => {
            const filtered = getFilteredHistoryRuns();
            if (e.target.checked) {
                filtered.forEach(r => state.historySelectedIds.add(r.id));
            } else {
                filtered.forEach(r => state.historySelectedIds.delete(r.id));
            }
            renderHistoryManagerList();
        });

        $('#historyManagerList').addEventListener('change', (e) => {
            const chk = e.target.closest('.history-item-check');
            if (!chk) return;
            if (chk.checked) state.historySelectedIds.add(chk.value);
            else state.historySelectedIds.delete(chk.value);
            updateHistoryBatchUi(getFilteredHistoryRuns());
        });

        $('#historyManagerList').addEventListener('click', async (e) => {
            const loadBtn = e.target.closest('.btn-hist-load');
            if (loadBtn) {
                const runId = loadBtn.dataset.id;
                closeHistModal();
                await loadAgentRunDetail(runId);
                $('#agentHistorySelect').value = runId;
                return;
            }
            const delBtn = e.target.closest('.btn-hist-del');
            if (delBtn) {
                const runId = delBtn.dataset.id;
                if (!confirm('确定删除这条历史排查记录吗？')) return;
                try {
                    await apiJson(`/api/agent/runs/${encodeURIComponent(runId)}`, { method: 'DELETE' });
                    state.historySelectedIds.delete(runId);
                    clearTimelineIfMatches([runId]);
                    await loadAgentRunsHistory();
                    showToast('✓ 已删除该条记录', 'info');
                } catch (err) {
                    showToast(err.message, 'error');
                }
            }
        });

        $('#btnBatchDeleteHistory').addEventListener('click', async () => {
            const ids = Array.from(state.historySelectedIds);
            if (ids.length === 0) return showToast('请先勾选需要删除的历史记录', 'error');
            if (!confirm(`确定批量删除选中的 ${ids.length} 条历史排查记录吗？`)) return;
            try {
                const res = await apiJson('/api/agent/runs/batch-delete', {
                    method: 'POST',
                    body: JSON.stringify({ runIds: ids })
                });
                state.historySelectedIds.clear();
                clearTimelineIfMatches(ids);
                await loadAgentRunsHistory();
                showToast(`✓ 已批量删除 ${res.deleted} 条记录`, 'success');
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        $('#btnClearAllHistoryInModal').addEventListener('click', async () => {
            if (!confirm('确定清空全部历史排查记录吗？（不会影响排查剧本和知识库）')) return;
            try {
                await apiJson('/api/agent/runs', { method: 'DELETE' });
                state.historySelectedIds.clear();
                clearTimelineIfMatches([state.agentRunId]);
                await loadAgentRunsHistory();
                showToast('✓ 已清空全部历史排查记录', 'info');
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        // 时间线单步重跑 / 编辑 / 删除
        $('#agentTimeline').addEventListener('click', async (e) => {
            const stepEl = e.target.closest('.agent-step');
            if (!stepEl || !stepEl.dataset.stepDbId) return;
            const dbId = Number(stepEl.dataset.stepDbId);

            const rerunBtn = e.target.closest('.btn-rerun-agent-step');
            if (rerunBtn) {
                const dsId = Number($('#agentDataSourceSelect').value) || 0;
                if (!dsId) {
                    showToast('请先在顶部选择需要连接的业务数据库', 'error');
                    $('#agentDataSourceSelect').focus();
                    return;
                }
                const st = state.agentCurrentSteps.find(x => x.id === dbId);
                rerunBtn.disabled = true;
                const oldText = rerunBtn.textContent;
                rerunBtn.textContent = '⏳';
                try {
                    const res = await apiJson(`/api/agent/steps/${dbId}/rerun`, {
                        method: 'POST',
                        body: JSON.stringify({ dataSourceId: dsId, sqlText: st?.sqlText || null })
                    });
                    const badge = stepEl.querySelector('[data-role="badge"]');
                    badge.className = 'agent-step-badge ok';
                    badge.textContent = '已重跑';
                    stepEl.querySelector('[data-role="summary"]').textContent = res.summary || '';
                    if (st) {
                        st.summary = res.summary || st.summary;
                        st.ok = true;
                    }
                    const sqlHtml = res.sql ? `<pre class="agent-code-pre">${escapeHtml(res.sql)}</pre>` : '';
                    const dispHtml = renderToolDisplayHtml(res.display);
                    stepEl.querySelector('[data-role="result"]').innerHTML =
                        `<details class="agent-step-body" open><summary>查看重跑结果详情</summary>${sqlHtml}${dispHtml}</details>`;
                    showToast(`✓ ${res.summary}`, 'success');
                } catch (err) {
                    showToast(err.message, 'error');
                } finally {
                    rerunBtn.disabled = false;
                    rerunBtn.textContent = oldText;
                }
                return;
            }

            if (e.target.closest('.btn-edit-agent-step')) {
                const st = state.agentCurrentSteps.find(x => x.id === dbId);
                if (st) openStepEditModal(st);
                return;
            }
            if (e.target.closest('.btn-del-agent-step')) {
                if (!confirm('确定从本次排查记录中删除这一步吗？')) return;
                try {
                    await apiJson(`/api/agent/steps/${dbId}`, { method: 'DELETE' });
                    stepEl.remove();
                    state.agentCurrentSteps = state.agentCurrentSteps.filter(x => x.id !== dbId);
                    showToast('已删除该排查步骤', 'info');
                    loadAgentRunsHistory();
                } catch (err) {
                    showToast(err.message, 'error');
                }
            }
        });

        $('#btnAddManualStep').addEventListener('click', () => {
            if (!state.agentRunId) return showToast('请先执行一次排查或选择历史记录', 'error');
            openStepEditModal(null);
        });

        const closeStepModal = () => $('#agentStepEditModal').classList.add('hidden');
        $('#btnCloseStepModal').addEventListener('click', closeStepModal);
        $('#btnCancelStepModal').addEventListener('click', closeStepModal);

        $('#btnSaveStepModal').addEventListener('click', async () => {
            const dbId = $('#editStepDbId').value;
            const payload = {
                toolName: $('#editStepToolName').value.trim() || 'manual',
                summary: $('#editStepSummary').value.trim(),
                sqlText: $('#editStepSql').value.trim() || null,
                arguments: $('#editStepArgs').value.trim(),
                ok: $('#editStepOk').checked
            };
            if (!payload.summary && !payload.sqlText) {
                return showToast('请至少填写步骤说明或关联 SQL', 'error');
            }
            try {
                if (dbId) {
                    const updated = await apiJson(`/api/agent/steps/${dbId}`, {
                        method: 'PUT',
                        body: JSON.stringify(payload)
                    });
                    const idx = state.agentCurrentSteps.findIndex(x => x.id === Number(dbId));
                    if (idx >= 0) state.agentCurrentSteps[idx] = updated;
                    renderPersistedStepCard(updated);
                    showToast('✓ 步骤已更新', 'success');
                } else {
                    const created = await apiJson(`/api/agent/runs/${encodeURIComponent(state.agentRunId)}/steps`, {
                        method: 'POST',
                        body: JSON.stringify(payload)
                    });
                    state.agentCurrentSteps.push(created);
                    renderPersistedStepCard(created);
                    showToast('✓ 已添加自定义排查步骤', 'success');
                    loadAgentRunsHistory();
                }
                closeStepModal();
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        // 将当前排查步骤保存为剧本
        $('#btnSaveStepsAsPlaybook').addEventListener('click', async () => {
            await loadPlaybooks();
            resetPlaybookForm();
            const q = $('#agentQuestionInput').value.trim();
            $('#pbTitle').value = q ? q.slice(0, 24) : '新排查剧本';
            $('#pbDesc').value = q;

            const converted = state.agentCurrentSteps
                .filter(s => s.toolName === 'execute_sql' || s.toolName === 'manual' || s.sqlText)
                .map((s, idx) => ({
                    order: idx + 1,
                    title: s.toolName === 'execute_sql' ? `执行查询：${(s.summary || '').slice(0, 24)}` : (s.toolName || `步骤 ${idx + 1}`),
                    instruction: s.summary || '',
                    sqlTemplate: s.sqlText || ''
                }));
            state.pbEditSteps = converted.length > 0
                ? converted
                : [{ order: 1, title: '', instruction: '', sqlTemplate: '' }];
            renderPlaybookStepsEditor();
            $('#playbookModal').classList.remove('hidden');
            showToast('已导入当前排查步骤，可继续增删改后保存为标准剧本', 'info');
        });

        // 剧本管理弹窗
        const closePb = () => $('#playbookModal').classList.add('hidden');
        $('#btnOpenPlaybooks').addEventListener('click', async () => {
            await loadPlaybooks();
            resetPlaybookForm();
            $('#playbookModal').classList.remove('hidden');
        });
        $('#btnClosePlaybookModal').addEventListener('click', closePb);
        $('#btnClosePlaybookFooter').addEventListener('click', closePb);
        $('#btnCancelPlaybookEdit').addEventListener('click', resetPlaybookForm);

        $('#btnAddPlaybookStep').addEventListener('click', () => {
            syncPlaybookStepsFromDom();
            state.pbEditSteps.push({ order: state.pbEditSteps.length + 1, title: '', instruction: '', sqlTemplate: '' });
            renderPlaybookStepsEditor();
        });

        $('#pbStepsEditor').addEventListener('click', (e) => {
            const card = e.target.closest('.pb-step-card');
            if (!card) return;
            const idx = Number(card.dataset.idx);
            syncPlaybookStepsFromDom();

            if (e.target.closest('.btn-pb-step-del')) {
                state.pbEditSteps.splice(idx, 1);
                renderPlaybookStepsEditor();
            } else if (e.target.closest('.btn-pb-step-up') && idx > 0) {
                [state.pbEditSteps[idx - 1], state.pbEditSteps[idx]] = [state.pbEditSteps[idx], state.pbEditSteps[idx - 1]];
                renderPlaybookStepsEditor();
            } else if (e.target.closest('.btn-pb-step-down') && idx < state.pbEditSteps.length - 1) {
                [state.pbEditSteps[idx + 1], state.pbEditSteps[idx]] = [state.pbEditSteps[idx], state.pbEditSteps[idx + 1]];
                renderPlaybookStepsEditor();
            }
        });

        $('#btnSavePlaybook').addEventListener('click', async () => {
            syncPlaybookStepsFromDom();
            const editId = $('#playbookEditId').value;
            const payload = {
                title: $('#pbTitle').value.trim(),
                keywords: $('#pbKeywords').value.trim(),
                description: $('#pbDesc').value.trim(),
                isEnabled: $('#pbEnabled').checked,
                steps: state.pbEditSteps
            };
            if (!payload.title) return showToast('请填写排查剧本名称', 'error');

            try {
                if (editId) {
                    await apiJson(`/api/playbooks/${editId}`, { method: 'PUT', body: JSON.stringify(payload) });
                    showToast('✓ 排查剧本已更新', 'success');
                } else {
                    await apiJson('/api/playbooks', { method: 'POST', body: JSON.stringify(payload) });
                    showToast('✓ 排查剧本已创建', 'success');
                }
                await loadPlaybooks();
                resetPlaybookForm();
            } catch (err) {
                showToast(err.message, 'error');
            }
        });

        $('#playbookList').addEventListener('click', async (e) => {
            const editBtn = e.target.closest('.btn-pb-edit');
            if (editBtn) {
                const pb = state.playbooks.find(p => String(p.id) === editBtn.dataset.id);
                if (!pb) return;
                $('#playbookEditId').value = pb.id;
                $('#playbookFormTitle').textContent = `编辑剧本：${pb.title}`;
                $('#btnCancelPlaybookEdit').classList.remove('hidden');
                $('#pbTitle').value = pb.title;
                $('#pbKeywords').value = pb.keywords || '';
                $('#pbDesc').value = pb.description || '';
                $('#pbEnabled').checked = !!pb.isEnabled;
                state.pbEditSteps = (pb.steps || []).map(s => ({ ...s }));
                renderPlaybookStepsEditor();
                return;
            }
            const delBtn = e.target.closest('.btn-pb-del');
            if (delBtn) {
                if (!confirm('确定删除该排查剧本吗？')) return;
                await apiJson(`/api/playbooks/${delBtn.dataset.id}`, { method: 'DELETE' });
                await loadPlaybooks();
                resetPlaybookForm();
                showToast('已删除排查剧本', 'info');
            }
        });

        bindKbRefPickerEvents();
    }

    // ==================== 从知识库秒搜引用到排查步骤 ====================
    function extractSqlFromKnowledgeItem(item) {
        const notes = (item.rootCauseNotes || '').trim();
        const reply = (item.standardReply || '').trim();
        let sql = '';

        const findSql = (text) => {
            if (!text) return '';
            const fenced = text.match(/```(?:sql)?\s*([\s\S]*?)```/i);
            if (fenced && fenced[1] && /\b(SELECT|WITH)\b/i.test(fenced[1])) {
                return fenced[1].trim();
            }
            const inline = text.match(/\b(?:WITH\s+[\s\S]+?\bSELECT|SELECT)\b[\s\S]+?(?=\n\s*\n|$)/i);
            if (inline && /\bFROM\b/i.test(inline[0])) {
                return inline[0].trim();
            }
            return '';
        };

        sql = findSql(notes) || findSql(reply);
        const instructionBase = notes || `参考知识卡：${item.title}`;
        const instruction = `${instructionBase}\n[引用知识卡 #${item.id}]`.trim();
        return { sql, instruction };
    }

    function openKbRefPicker(targetMode) {
        state.kbRefTarget = targetMode;
        const catSel = $('#kbRefCategorySelect');
        catSel.innerHTML = '<option value="">全部模块分类</option>' +
            (state.categories || []).map(c => `<option value="${escapeHtml(c)}">${escapeHtml(c)}</option>`).join('');

        const sys = ($('#agentSystemInput')?.value || '').trim().toLowerCase();
        const matchedCat = sys
            ? (state.categories || []).find(c => c.toLowerCase() === sys || c.toLowerCase().includes(sys) || sys.includes(c.toLowerCase()))
            : '';
        catSel.value = matchedCat || '';

        $('#kbRefSearchInput').value = '';
        $('#kbRefPickerModal').classList.remove('hidden');
        runKbRefSearch();
        setTimeout(() => $('#kbRefSearchInput').focus(), 60);
    }

    async function runKbRefSearch() {
        const q = $('#kbRefSearchInput').value.trim();
        const cat = $('#kbRefCategorySelect').value;
        try {
            const url = `/api/knowledge/search?q=${encodeURIComponent(q)}&category=${encodeURIComponent(cat)}&topK=20`;
            const results = await apiJson(url);
            state.kbRefResults = results || [];
            renderKbRefResults();
        } catch (err) {
            showToast(err.message, 'error');
        }
    }

    function renderKbRefResults() {
        const box = $('#kbRefResultsList');
        if (!box) return;
        if (state.kbRefResults.length === 0) {
            box.innerHTML = '<div class="empty-state" style="padding:28px;">未搜到匹配的知识卡，可尝试更换关键词或切换为「全部模块分类」</div>';
            return;
        }
        box.innerHTML = state.kbRefResults.map(r => {
            const it = r.item;
            const hasSql = /\bSELECT\b/i.test((it.rootCauseNotes || '') + '\n' + (it.standardReply || ''));
            return `
                <div class="history-mgr-item">
                    <div style="flex:1;min-width:0;">
                        <div class="history-mgr-title">
                            <span class="badge badge-cat">${escapeHtml(it.category)}</span>
                            <span>${escapeHtml(it.title)}</span>
                            ${hasSql ? '<span class="badge badge-ok">含 SQL</span>' : ''}
                        </div>
                        <div class="history-mgr-meta">
                            <span>#ID ${it.id}</span>
                            ${r.score > 0 ? `<span>匹配度 ${r.score.toFixed(1)}</span>` : `<span>复用 ${it.useCount} 次</span>`}
                            ${it.keywords ? `<span>关键词：${escapeHtml(it.keywords)}</span>` : ''}
                        </div>
                        ${it.rootCauseNotes ? `<div class="kb-ref-notes">${escapeHtml(it.rootCauseNotes)}</div>` : ''}
                    </div>
                    <div style="flex-shrink:0;">
                        <button type="button" class="btn btn-primary btn-sm btn-pick-kb-ref" data-id="${it.id}">引用为步骤</button>
                    </div>
                </div>
            `;
        }).join('');
    }

    function bindKbRefPickerEvents() {
        const closePicker = () => $('#kbRefPickerModal').classList.add('hidden');
        $('#btnCloseKbRefModal').addEventListener('click', closePicker);
        $('#btnCloseKbRefFooter').addEventListener('click', closePicker);

        $('#btnPickKbForPlaybook').addEventListener('click', () => openKbRefPicker('playbook'));
        $('#btnPickKbForStep').addEventListener('click', () => openKbRefPicker('step'));

        $('#kbRefSearchInput').addEventListener('input', () => {
            clearTimeout(state.kbRefTimer);
            state.kbRefTimer = setTimeout(runKbRefSearch, 140);
        });
        $('#kbRefCategorySelect').addEventListener('change', runKbRefSearch);

        $('#kbRefResultsList').addEventListener('click', (e) => {
            const btn = e.target.closest('.btn-pick-kb-ref');
            if (!btn) return;
            const id = Number(btn.dataset.id);
            const hit = state.kbRefResults.find(r => r.item.id === id);
            if (!hit) return;

            const it = hit.item;
            const { sql, instruction } = extractSqlFromKnowledgeItem(it);

            if (state.kbRefTarget === 'playbook') {
                syncPlaybookStepsFromDom();
                const isOnlyEmpty = state.pbEditSteps.length === 1
                    && !state.pbEditSteps[0].title.trim()
                    && !state.pbEditSteps[0].instruction.trim()
                    && !state.pbEditSteps[0].sqlTemplate.trim();
                const newStep = {
                    order: isOnlyEmpty ? 1 : state.pbEditSteps.length + 1,
                    title: it.title,
                    instruction,
                    sqlTemplate: sql
                };
                if (isOnlyEmpty) state.pbEditSteps = [newStep];
                else state.pbEditSteps.push(newStep);
                renderPlaybookStepsEditor();
                const editor = $('#pbStepsEditor');
                editor.scrollTop = editor.scrollHeight;
                showToast(`✓ 已从知识卡 #${it.id} 引用并生成剧本步骤`, 'success');
            } else if (state.kbRefTarget === 'step') {
                $('#editStepToolName').value = it.title;
                $('#editStepSummary').value = instruction;
                if (sql) $('#editStepSql').value = sql;
                showToast(`✓ 已从知识卡 #${it.id} 填充步骤信息`, 'success');
            }
            closePicker();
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
