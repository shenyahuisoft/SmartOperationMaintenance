$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Runtime.WindowsRuntime
Add-Type -AssemblyName System.Drawing

$null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Media.Ocr.OcrResult, Windows.Foundation, ContentType = WindowsRuntime]

$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and
    $_.GetParameters().Count -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
})[0]

function Await-WinRt($WinRtOp, [Type]$ResultType) {
    $asTask = $asTaskGeneric.MakeGenericMethod($ResultType)
    $netTask = $asTask.Invoke($null, @($WinRtOp))
    $netTask.Wait(-1) | Out-Null
    return $netTask.Result
}

$ocrEngine = $null
foreach ($tag in @('zh-Hans-CN', 'zh-CN', 'zh-Hans')) {
    try {
        $lang = New-Object Windows.Globalization.Language($tag)
        if ([Windows.Media.Ocr.OcrEngine]::IsLanguageSupported($lang)) {
            $ocrEngine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($lang)
            if ($null -ne $ocrEngine) { break }
        }
    } catch {}
}
if ($null -eq $ocrEngine) {
    $ocrEngine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
}

if ($null -eq $ocrEngine) {
    [Console]::Out.WriteLine("ERR:Windows 系统未检测到可用的离线 OCR 语言包")
    [Console]::Out.Flush()
    exit 1
}

$engineName = "Windows 离线 OCR ($($ocrEngine.RecognizerLanguage.LanguageTag))"
$engineNameB64 = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($engineName))
[Console]::Out.WriteLine("READY:$engineNameB64")
[Console]::Out.Flush()

while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line -or $line -eq 'EXIT') { break }
    if ([string]::IsNullOrWhiteSpace($line)) { continue }

    $srcImg = $null
    $canvas = $null
    $g = $null
    $ms = $null

    try {
        $filePath = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line.Trim()))
        $srcImg = [System.Drawing.Image]::FromFile($filePath)

        # 对小尺寸截图自动 2 倍放大 + 24px 白边 + 透明底转白底，大幅提升企微弹窗小字识别率
        $scale = 1.0
        if ($srcImg.Width -lt 1000 -or $srcImg.Height -lt 320) {
            $scale = 2.0
        }
        $targetW = [int]($srcImg.Width * $scale)
        $targetH = [int]($srcImg.Height * $scale)
        if ($targetW -gt 3800 -or $targetH -gt 3800) {
            $scale = 1.0
            $targetW = $srcImg.Width
            $targetH = $srcImg.Height
        }

        $pad = 24
        $canvas = New-Object System.Drawing.Bitmap(($targetW + $pad * 2), ($targetH + $pad * 2), [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($canvas)
        $g.Clear([System.Drawing.Color]::White)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.DrawImage($srcImg, $pad, $pad, $targetW, $targetH)

        $ms = New-Object System.IO.MemoryStream
        $canvas.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $ms.Position = 0

        $ras = [System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($ms)
        $decoder = Await-WinRt ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($ras)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $softBmp = Await-WinRt ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
        $ocrResult = Await-WinRt ($ocrEngine.RecognizeAsync($softBmp)) ([Windows.Media.Ocr.OcrResult])

        $lines = New-Object System.Collections.Generic.List[string]
        foreach ($ocrLine in $ocrResult.Lines) {
            if (-not [string]::IsNullOrWhiteSpace($ocrLine.Text)) {
                $lines.Add($ocrLine.Text.Trim())
            }
        }

        $joined = [string]::Join("`n", $lines)
        $b64 = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($joined))
        [Console]::Out.WriteLine("OK:$($lines.Count):$b64")
        [Console]::Out.Flush()
    }
    catch {
        $errMsg = $_.Exception.Message
        $errB64 = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($errMsg))
        [Console]::Out.WriteLine("ERR:$errB64")
        [Console]::Out.Flush()
    }
    finally {
        if ($null -ne $g) { $g.Dispose() }
        if ($null -ne $canvas) { $canvas.Dispose() }
        if ($null -ne $srcImg) { $srcImg.Dispose() }
        if ($null -ne $ms) { $ms.Dispose() }
    }
}
