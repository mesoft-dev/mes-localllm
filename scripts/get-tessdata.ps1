# Downloads the Turkish and English language files that scanned-page reading (OCR) needs.
# They go into the "tessdata" folder at the repository root, which the API finds on its own.
# Source: https://github.com/tesseract-ocr/tessdata_fast (Apache-2.0), about 8 MB in total.
$ErrorActionPreference = 'Stop'
$target = Join-Path (Split-Path $PSScriptRoot -Parent) 'tessdata'
New-Item -ItemType Directory -Force $target | Out-Null

foreach ($lang in 'tur', 'eng') {
    $file = Join-Path $target "$lang.traineddata"
    if (Test-Path $file) { Write-Host "$lang.traineddata is already there."; continue }
    Write-Host "Downloading $lang.traineddata ..."
    Invoke-WebRequest "https://github.com/tesseract-ocr/tessdata_fast/raw/main/$lang.traineddata" -OutFile $file
}
Write-Host "Done. Restart the API so it picks the files up."
