# Copyright (c) Erickson Lopez. MIT License.
# Unit tests for verify-benchmark-gate.ps1

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$scriptPath = Join-Path $PSScriptRoot "verify-benchmark-gate.ps1"
$testTempDir = Join-Path $PSScriptRoot "temp-bench-test"

if (Test-Path $testTempDir) { Remove-Item -Path $testTempDir -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $testTempDir "reports") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $testTempDir "baseline") -Force | Out-Null

$reportsDir = Join-Path $testTempDir "reports"
$baselineDir = Join-Path $testTempDir "baseline"
$baselineFile = Join-Path $baselineDir "baseline.json"

function Run-Gate($repDir, $baseFile, [double]$threshold = 5.0) {
    $pinfo = New-Object System.Diagnostics.ProcessStartInfo
    $pinfo.FileName = "powershell.exe"
    $pinfo.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$scriptPath`" -ReportDir `"$repDir`" -BaselinePath `"$baseFile`" -MaxLatencyRegressionPercent $threshold"
    $pinfo.RedirectStandardOutput = $true
    $pinfo.RedirectStandardError = $true
    $pinfo.UseShellExecute = $false

    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $pinfo
    $p.Start() | Out-Null
    $stdout = $p.StandardOutput.ReadToEnd()
    $stderr = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    return [PSCustomObject]@{
        ExitCode = $p.ExitCode
        Stdout   = $stdout
        Stderr   = $stderr
    }
}

Write-Host "Running tests for verify-benchmark-gate.ps1...`n" -ForegroundColor Cyan
$failures = 0

try {
    # Test 1: No reports found (should exit 0 with warning)
    & {
        $emptyDir = Join-Path $testTempDir "empty"
        New-Item -ItemType Directory -Path $emptyDir -Force | Out-Null
        $res = Run-Gate $emptyDir $baselineFile
        if ($res.ExitCode -eq 0 -and $res.Stdout -match "No BenchmarkDotNet JSON reports") {
            Write-Host "[PASS] Test 1 Passed: Missing reports directory exits 0 with warning." -ForegroundColor Green
        } else {
            Write-Host "[FAIL] Test 1 Failed: Expected exit 0 with warning, got exit $($res.ExitCode)" -ForegroundColor Red
            $script:failures++
        }
    }

    # Test 2: Clean 0B and within baseline
    & {
        $baselineData = @{
            Benchmarks = @{
                "Bind_Success_TState" = @{ MeanNs = 10.0; AllocatedBytes = 0 }
                "Map_Success_TState"  = @{ MeanNs = 5.0;  AllocatedBytes = 0 }
                "Success_NonGeneric"  = @{ MeanNs = 1.0;  AllocatedBytes = 0 }
            }
        } | ConvertTo-Json -Depth 5
        Set-Content -Path $baselineFile -Value $baselineData -Encoding utf8

        $reportData = @{
            Title = "CleanReport"
            Benchmarks = @(
                @{
                    Method = "Bind_Success_TState"
                    Statistics = @{ Mean = 10.2 }
                    Memory = @{ BytesAllocatedPerOperation = 0 }
                },
                @{
                    Method = "Map_Success_TState"
                    Statistics = @{ Mean = 4.9 }
                    Memory = @{ BytesAllocatedPerOperation = 0 }
                },
                @{
                    Method = "Success_NonGeneric"
                    Statistics = @{ Mean = 1.03 }
                    Memory = @{ BytesAllocatedPerOperation = 0 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $reportData -Encoding utf8

        $res = Run-Gate $reportsDir $baselineFile
        if ($res.ExitCode -eq 0 -and $res.Stdout -match "BENCHMARK GATE PASSED") {
            Write-Host "[PASS] Test 2 Passed: Clean 0B and valid latency passes gate." -ForegroundColor Green
        } else {
            Write-Host "[FAIL] Test 2 Failed: Expected pass, got exit $($res.ExitCode). Stdout: $($res.Stdout)" -ForegroundColor Red
            $script:failures++
        }
    }

    # Test 3: Zero-Allocation violation (AllocatedBytes > 0 on hot path)
    & {
        $badAllocReport = @{
            Title = "BadAllocReport"
            Benchmarks = @(
                @{
                    Method = "Bind_Success_TState"
                    Statistics = @{ Mean = 10.0 }
                    Memory = @{ BytesAllocatedPerOperation = 24 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $badAllocReport -Encoding utf8

        $res = Run-Gate $reportsDir $baselineFile
        if ($res.ExitCode -eq 1 -and $res.Stdout -match "Zero-allocation invariant VIOLATED") {
            Write-Host "[PASS] Test 3 Passed: Hot-path allocation (> 0 B) triggers gate failure." -ForegroundColor Green
        } else {
            Write-Host "[FAIL] Test 3 Failed: Expected failure on allocation > 0, got exit $($res.ExitCode)" -ForegroundColor Red
            $script:failures++
        }
    }

    # Test 4: Latency regression violation (> 5% slower than baseline)
    & {
        $badLatencyReport = @{
            Title = "BadLatencyReport"
            Benchmarks = @(
                @{
                    Method = "Success_NonGeneric"
                    Statistics = @{ Mean = 1.15 }
                    Memory = @{ BytesAllocatedPerOperation = 0 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $badLatencyReport -Encoding utf8

        $res = Run-Gate $reportsDir $baselineFile -threshold 5.0
        if ($res.ExitCode -eq 1 -and $res.Stdout -match "Latency regressed") {
            Write-Host "[PASS] Test 4 Passed: Latency regression (+15% > +5%) triggers gate failure." -ForegroundColor Green
        } else {
            Write-Host "[FAIL] Test 4 Failed: Expected failure on latency regression, got exit $($res.ExitCode)" -ForegroundColor Red
            $script:failures++
        }
    }

    # Test 5: Domain-specific / baseline-declared ZeroAlloc method violation (non-Result method)
    & {
        $domainBaseline = @{
            Benchmarks = @{
                "CustomCrypto_Hash" = @{ MeanNs = 100.0; AllocatedBytes = 0; ZeroAlloc = $true }
            }
        } | ConvertTo-Json -Depth 5
        Set-Content -Path $baselineFile -Value $domainBaseline -Encoding utf8

        $domainReport = @{
            Title = "DomainReport"
            Benchmarks = @(
                @{
                    Method = "CustomCrypto_Hash"
                    Statistics = @{ Mean = 100.0 }
                    Memory = @{ BytesAllocatedPerOperation = 16 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $domainReport -Encoding utf8

        $res = Run-Gate $reportsDir $baselineFile
        if ($res.ExitCode -eq 1 -and $res.Stdout -match "Zero-allocation invariant VIOLATED: Method 'CustomCrypto_Hash'") {
            Write-Host "[PASS] Test 5 Passed: Baseline-declared zero-alloc method triggers failure when allocating > 0 B." -ForegroundColor Green
        } else {
            Write-Host "[FAIL] Test 5 Failed: Expected failure for CustomCrypto_Hash, got exit $($res.ExitCode)" -ForegroundColor Red
            $script:failures++
        }
    }

    # Test 6: Rate-limiting synchronous TryAcquire method must enforce 0 B by default ZeroAllocPattern
    & {
        $emptyBaseline = @{ Benchmarks = @{} } | ConvertTo-Json -Depth 5
        Set-Content -Path $baselineFile -Value $emptyBaseline -Encoding utf8

        $tryAcquireReport = @{
            Title = "RateLimiterTryAcquireReport"
            Benchmarks = @(
                @{
                    Method = "EricksonLopez_FixedWindow_TryAcquire"
                    Statistics = @{ Mean = 45.0 }
                    Memory = @{ BytesAllocatedPerOperation = 144 }
                }
            )
        } | ConvertTo-Json -Depth 5
        Set-Content -Path (Join-Path $reportsDir "BenchmarkRun-clean-report.json") -Value $tryAcquireReport -Encoding utf8

        $res = Run-Gate $reportsDir $baselineFile
        if ($res.ExitCode -eq 1 -and $res.Stdout -match "Zero-allocation invariant VIOLATED: Method 'EricksonLopez_FixedWindow_TryAcquire'") {
            Write-Host "[PASS] Test 6 Passed: RateLimiter *_TryAcquire enforces 0 B heap allocation invariant." -ForegroundColor Green
        } else {
            Write-Host "[FAIL] Test 6 Failed: Expected failure for EricksonLopez_FixedWindow_TryAcquire allocating 144 B, got exit $($res.ExitCode)" -ForegroundColor Red
            $script:failures++
        }
    }
}
finally {
    if (Test-Path $testTempDir) {
        Remove-Item -Path $testTempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($failures -gt 0) {
    Write-Host "`n[FAIL] $failures verify-benchmark-gate test(s) FAILED." -ForegroundColor Red
    exit 1
}

Write-Host "`nAll 6 verify-benchmark-gate tests passed successfully!" -ForegroundColor Green
exit 0
