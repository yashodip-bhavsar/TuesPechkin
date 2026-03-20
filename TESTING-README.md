# Testing the Threading Improvements

This document explains how to test the new threading implementations for TuesPechkin.

## Quick Start

### Option 1: PowerShell (Recommended)
```powershell
.\run-tests.ps1
```

### Option 2: Batch File
```cmd
build-and-test.bat
```

### Option 3: Manual Build and Test
```cmd
# Restore packages
nuget restore TuesPechkin.sln

# Build solution
msbuild TuesPechkin.sln /p:Configuration=Debug

# Run unit tests
vstest.console.exe TuesPechkin.Tests\bin\Debug\TuesPechkin.Tests.dll

# Run demo (optional)
ThreadingDemo\bin\Debug\ThreadingDemo.exe
```

## Test Files Created

### Unit Tests

1. **AsyncThreadSafeConverterTests.cs**
   - Tests async conversion functionality
   - Verifies cancellation support
   - Confirms thread pool efficiency
   - Tests event handling

2. **ConverterPoolTests.cs**
   - Tests parallel processing with ConverterPool
   - Tests async functionality with AsyncConverterPool
   - Verifies concurrency limits
   - Tests event forwarding

3. **PerformanceComparisonTests.cs**
   - Benchmarks all implementations
   - Compares throughput and response times
   - Measures thread pool impact
   - Generates performance reports

### Demo Application

**ThreadingDemo** - Interactive console app that:
- Runs all 4 implementations side-by-side
- Shows real-time progress
- Displays performance metrics
- Demonstrates thread pool impact

## What to Expect

### Test Results

When you run the tests, you should see:

✅ **Passing Tests**:
- Basic conversion functionality
- Multiple sequential conversions
- Concurrent conversion handling
- Event firing
- Exception propagation

⚠️ **Tests that may fail**:
- Tests requiring internet connectivity (URL conversions)
- Tests if wkhtmltox.dll is not properly deployed
- Cancellation tests (timing-dependent)

### Performance Benchmarks

Expected results for 10 concurrent conversions:

| Implementation | Time | Throughput | Thread Pool Impact |
|----------------|------|------------|--------------------|
| ThreadSafeConverter | ~30-40s | Low | High (10 threads blocked) |
| AsyncThreadSafeConverter | ~30-40s | Low | Low (threads freed) |
| ConverterPool (N=4) | ~8-12s | High | High (10 threads blocked) |
| AsyncConverterPool (N=4) | ~8-12s | High | Low (threads freed) |

*Note: Actual times depend on your hardware and wkhtmltopdf conversion speed*

## Running Individual Tests

### From Visual Studio

1. Open `TuesPechkin.sln`
2. Build solution (Ctrl+Shift+B)
3. Open Test Explorer (Test > Test Explorer)
4. Run all tests or specific test classes

### From Command Line

Run specific test class:
```cmd
vstest.console.exe TuesPechkin.Tests\bin\Debug\TuesPechkin.Tests.dll /Tests:AsyncThreadSafeConverterTests
```

Run specific test method:
```cmd
vstest.console.exe TuesPechkin.Tests\bin\Debug\TuesPechkin.Tests.dll /Tests:ConvertAsync_WithValidDocument_ReturnsValidPdf
```

## Demo Application

The `ThreadingDemo` console application provides an interactive demonstration:

### What it does:
1. Runs ThreadSafeConverter (baseline)
2. Runs AsyncThreadSafeConverter (async improvement)
3. Runs ConverterPool (parallel improvement)
4. Runs AsyncConverterPool (best of both)

### What you'll see:
- Real-time conversion progress
- Thread pool statistics
- Performance metrics
- Side-by-side comparisons

### Sample Output:
```
╔═══════════════════════════════════════════════════════════════╗
║    TuesPechkin Threading Improvements Demonstration          ║
╚═══════════════════════════════════════════════════════════════╝

Configuration:
  • Concurrent requests: 10
  • Document type: HTML string
  • Pool size: 4 converters

━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
TEST 1: ThreadSafeConverter (Current Implementation)
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

Starting conversions...
  [00] Started
  [00] ✓ Completed (15,234 bytes)
  [01] Started
  [01] ✓ Completed (15,234 bytes)
  ...

┌─────────────────────────────────────────────────────────┐
│ Results: ThreadSafeConverter                            │
├─────────────────────────────────────────────────────────┤
│ Total time:              35,234 ms                      │
│ Average per request:      3,523 ms                      │
│ Throughput:               0.28 requests/sec             │
│ Parallelism:                   1                        │
│ Thread pool (start):           8                        │
│ Thread pool (peak):           18                        │
│ Thread pool (end):             8                        │
└─────────────────────────────────────────────────────────┘

⚠️  Issues:
    • All conversions serialized (one at a time)
    • 10 thread pool threads blocked during execution
    • Poor scalability in ASP.NET applications
```

## Troubleshooting

### Build Errors

**Error: Cannot find wkhtmltox.dll**
- Ensure you have TuesPechkin.Wkhtmltox.Win32 or Win64 package installed
- Check that the DLL is copied to output directory

**Error: async/await not supported**
- Ensure project targets .NET Framework 4.5 or higher
- Check TargetFrameworkVersion in .csproj files

### Test Failures

**Tests timeout**
- Increase test timeout in test settings
- Ensure wkhtmltox.dll is accessible
- Check antivirus isn't blocking execution

**Conversion errors**
- Verify wkhtmltox.dll version (0.12.2 recommended)
- Check if Visual C++ 2013 runtime is installed
- Try using local HTML instead of URLs

**Thread pool tests fail**
- These tests are timing-sensitive
- Results may vary based on system load
- Focus on relative differences, not absolute numbers

## Interpreting Results

### Success Criteria

✅ **All implementations complete successfully**
- All PDFs generated correctly
- No exceptions thrown
- Events fire properly

✅ **Performance improvements**
- Pool implementations ~3-4x faster
- Async implementations show lower thread pool usage

✅ **Backward compatibility**
- Existing tests still pass
- Sync APIs work alongside async

### What the Numbers Mean

**Total time**: How long all conversions took
- Lower is better
- Pool implementations should be ~4x faster

**Throughput**: Conversions per second
- Higher is better
- Indicates overall system capacity

**Thread pool threads**: Number of threads in use
- Lower peak indicates better async behavior
- High peak with sync implementations is expected

## Next Steps

After testing:

1. **Review performance benchmarks** in test output
2. **Choose implementation** based on your scenario
3. **Integrate into your application** using examples
4. **Load test** in your environment before production
5. **Monitor metrics** after deployment

## Support

If you encounter issues:

1. Check this README for troubleshooting
2. Review `THREADING-USAGE-EXAMPLES.md` for implementation guidance
3. Check `THREADING-IMPROVEMENTS-SUMMARY.md` for architecture details
4. Open an issue with:
   - Test output
   - System specs
   - Error messages
   - Expected vs actual behavior
