# Run once per local day. Take an exclusive lease before extracting any private details.
$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$root=Join-Path $base '../../src/MetaGrow.Api/App_Data/References/SurveyCurrent'
[void][IO.Directory]::CreateDirectory($root)
$lease=[IO.File]::Open((Join-Path $root 'refresh.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
try {
    # Never redirect or log this pipe. The Python process stores only the local reference projections.
    $OutputEncoding=[Text.UTF8Encoding]::new($false)
    & (Join-Path $base 'Read-Surveys.ps1') -Mode Refresh | python -X utf8 (Join-Path $PSScriptRoot 'refresh.py')
    if ($LASTEXITCODE -ne 0) { throw 'Survey refresh failed. Check the last verified manifest.' }
} finally {
    $lease.Dispose()
}
