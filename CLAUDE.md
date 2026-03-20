# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

TuesPechkin is a .NET wrapper for the wkhtmltopdf library (version 0.12.2), enabling HTML-to-PDF and HTML-to-image conversion in .NET applications. It targets .NET 2.0+ and supports both 32-bit and 64-bit processes. This is a Windows-only library.

**Key constraint**: The underlying wkhtmltopdf library is NOT thread-safe and requires single-threaded execution. The library's architecture is specifically designed to handle this constraint.

## Build and Test Commands

```bash
# Build entire solution (Debug or Release)
msbuild TuesPechkin.sln /p:Configuration=Debug
msbuild TuesPechkin.sln /p:Configuration=Release

# Build specific project
msbuild TuesPechkin/TuesPechkin.csproj /p:Configuration=Debug

# Run tests (requires Visual Studio Test Runner or MSTest)
# Tests are in TuesPechkin.Tests project, use Visual Studio Test Explorer or:
vstest.console.exe TuesPechkin.Tests\bin\Debug\TuesPechkin.Tests.dll
```

Note: The test project uses MSTest framework and requires x86 platform configuration.

## Core Architecture

The library is built on a layered abstraction model to provide flexibility and support different deployment scenarios:

### 1. Deployment Layer (IDeployment)

Represents the folder containing wkhtmltox.dll. Three implementations:

- **StaticDeployment**: Points to a fixed path where wkhtmltox.dll exists
- **TempFolderDeployment**: Creates a temp folder based on app base directory and process bitness
- **EmbeddedDeployment** (abstract): Extracts embedded DLL resources to a deployment location
  - Win32EmbeddedDeployment and Win64EmbeddedDeployment (available as separate NuGet packages)
  - Requires another IDeployment (typically TempFolderDeployment) to specify extraction target

### 2. Toolset Layer (IToolset)

Manages the native wkhtmltox.dll library and exposes its functions through P/Invoke. Two main implementations:

- **PdfToolset**: Wraps wkhtmltopdf functions for HTML-to-PDF conversion
- **ImageToolset**: Wraps wkhtmltoimage functions for HTML-to-image conversion
- **RemotingToolset<TToolset>**: Special wrapper that creates a separate AppDomain and hosts the toolset there
  - Required for IIS-hosted applications to handle AppDomain recycling
  - Handles DLL unloading via WinApiHelper.FreeLibrary
- **NestingToolset** (abstract): Base class for toolset wrappers, provides BeforeUnload event

### 3. Converter Layer (IConverter)

Orchestrates the conversion process by coordinating toolset operations:

- **StandardConverter**: Single-threaded, suitable for simple console apps
- **ThreadSafeConverter**: Manages a dedicated background thread for conversions
  - Required for multi-threaded applications and IIS
  - Queues conversion tasks and executes them serially on the background thread
  - Uses Monitor/Pulse for thread synchronization
  - Must be kept as a singleton (one instance per app pool/process)

**CRITICAL**: Only ONE converter instance should exist per application pool/process. Create once and reuse.

### 4. Document Model (IDocument/IObject/ISettings)

Defines the HTML content and conversion settings:

- **IDocument**: Represents a complete conversion job (e.g., HtmlToPdfDocument, HtmlToImageDocument)
  - Contains GlobalSettings (document-level settings)
  - Contains collection of IObject instances (pages/sections to convert)
- **IObject**: Represents a single HTML source (e.g., ObjectSettings)
  - Can be a URL (PageUrl property) or raw HTML (HtmlText/RawData property)
  - Contains HeaderSettings, FooterSettings, WebSettings, LoadSettings
- **ISettings**: Marker interface indicating class has WkhtmltoxSettingAttribute properties
- **WkhtmltoxSettingAttribute**: Marks properties that map to wkhtmltopdf settings
  - Settings are applied via reflection by crawling the document tree

The converter recursively crawls IDocument for all ISettings properties and applies WkhtmltoxSettingAttribute-decorated properties to the native library's settings structures.

## Native Interop

- **WkhtmltoxBindings.cs**: Contains all P/Invoke declarations for wkhtmltox.dll
- Uses unsafe code and custom UTF8Marshaller for string handling
- Callbacks (StringCallback, IntCallback, VoidCallback) bridge native to managed events
- DelegateRegistry prevents callback delegates from being garbage collected during native calls

## Threading Model Details

The wkhtmltopdf library uses WebKit internally and requires:
1. All operations on a single thread
2. That thread must have initialized the library via wkhtmltopdf_init()

**ThreadSafeConverter implementation**:
- Creates a dedicated background thread on first use
- Maintains a task queue (List<Task>)
- Uses Monitor.Wait/Pulse for synchronization
- All Convert() calls are marshaled to the background thread
- Thread stops when converter is disposed or explicitly stopped

**RemotingToolset AppDomain isolation**:
- Creates new AppDomain with unique name (tuespechkin_{guid})
- Loads toolset in remote domain via Activator.CreateInstanceFrom
- On unload: calls FreeLibrary repeatedly until DLL reference count reaches zero
- Listens to CurrentDomain.DomainUnload for IIS app pool recycling

## Development Workflow (Git Flow)

- **develop**: Main development branch for new features
- **hotfix**: Branch off for bug fixes
- **main/master**: Production releases

When submitting pull requests:
- Branch off **develop** for new features
- Branch off **hotfix** for bug fixes

## Project Structure

```
TuesPechkin/                    # Main library
  ├── Interfaces/               # Core abstractions (IConverter, IToolset, IDeployment, etc.)
  ├── Document/                 # Document model (HtmlToPdfDocument, ObjectSettings, GlobalSettings, etc.)
  ├── Util/                     # Internal utilities (callbacks, marshaling, WinApiHelper)
  ├── *Converter.cs             # StandardConverter, ThreadSafeConverter
  ├── *Toolset.cs              # PdfToolset, ImageToolset, RemotingToolset, NestingToolset
  ├── *Deployment.cs           # StaticDeployment, TempFolderDeployment, EmbeddedDeployment
  └── WkhtmltoxBindings.cs     # Native P/Invoke declarations

TuesPechkin.Tests/              # Unit tests (MSTest)
TuesPechkin.TestFormsApp/       # WinForms example application
TuesPechkin.TestWebApp/         # ASP.NET example application
TuesPechkin.Wkhtmltox.Win32/    # Embedded 32-bit wkhtmltox.dll (separate NuGet)
TuesPechkin.Wkhtmltox.Win64/    # Embedded 64-bit wkhtmltox.dll (separate NuGet)
```

## Important Code Patterns

**Typical usage pattern for IIS**:
```csharp
// Create ONCE per application pool and store statically
IConverter converter = new ThreadSafeConverter(
    new RemotingToolset<PdfToolset>(
        new Win32EmbeddedDeployment(
            new TempFolderDeployment())));

// Reuse for all conversions
byte[] pdf = converter.Convert(document);
```

**Event subscription**: IConverter exposes events (Begin, PhaseChange, ProgressChange, Warning, Error, Finish) that fire during conversion. These are marshaled across thread boundaries by ThreadSafeConverter.

**Settings inheritance**: All settings classes inherit from ISettings. The StandardConverter.CreateConverter method uses reflection to find all properties decorated with WkhtmltoxSettingAttribute and applies them to the native converter.

## Common Issues

1. **"Only one converter per process" limitation**: wkhtmltopdf library limitation. Workaround being researched for future versions.

2. **DLL not found**: Ensure wkhtmltox.dll and dependencies are deployed correctly. Use EmbeddedDeployment with TempFolderDeployment for automatic handling.

3. **Thread safety violations**: Always use ThreadSafeConverter for multi-threaded apps. Never create multiple converter instances.

4. **AppDomain unload in IIS**: Use RemotingToolset<TToolset> wrapper to handle IIS app pool recycling gracefully.

5. **Visual C++ 2013 runtime required**: The Win32/Win64 NuGet packages require VC++ 2013 runtime. Alternative is to use MingW build from wkhtmltopdf website.

## Threading Solutions (NEW)

The original `ThreadSafeConverter` has significant performance limitations:
- **Single-threaded bottleneck**: All conversions are serialized on one background thread
- **Thread pool exhaustion**: Calling threads block on `Monitor.Wait()`, tying up thread pool threads
- **Poor scalability**: With 10 concurrent requests taking 3s each, total time is 30s instead of 3s

### Available Solutions

**1. AsyncThreadSafeConverter** (recommended for ASP.NET)
- Drop-in async replacement for ThreadSafeConverter
- Uses `TaskCompletionSource` instead of blocking Monitor.Wait
- Frees thread pool threads while conversions run
- Still serialized (one at a time) but much better for web apps
- File: `AsyncThreadSafeConverter.cs`

**2. ConverterPool** (recommended for background jobs)
- Creates N parallel converters, each with dedicated thread
- True parallelism: N conversions run simultaneously
- Uses semaphore to limit concurrency
- Blocking API (ties up thread pool threads)
- File: `ConverterPool.cs`

**3. AsyncConverterPool** (recommended for high-traffic ASP.NET)
- Combines async API + parallel processing
- Best of both worlds: true parallelism + thread pool efficiency
- Uses `SemaphoreSlim.WaitAsync()` for non-blocking waits
- Production-ready for high-load scenarios
- File: `ConverterPool.cs`

### Performance Comparison (20 concurrent requests @ 3s each)

| Implementation | Total Time | Thread Pool Impact |
|----------------|------------|-------------------|
| ThreadSafeConverter | 60s | High (20 blocked) |
| AsyncThreadSafeConverter | 60s | Low (freed) |
| ConverterPool (N=4) | 15s | High (20 blocked) |
| AsyncConverterPool (N=4) | 15s | Low (freed) |

### Usage Examples

See `THREADING-USAGE-EXAMPLES.md` for detailed code examples.

**Quick example - ASP.NET Core:**
```csharp
// Startup.cs
services.AddSingleton<IConverterAsync>(sp =>
    new AsyncConverterPool(
        toolsetFactory: () => new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(new TempFolderDeployment())),
        poolSize: 4));

// Controller.cs
public async Task<IActionResult> GeneratePdf(int id, CancellationToken ct)
{
    var doc = new HtmlToPdfDocument { Objects = { new ObjectSettings { ... } } };
    byte[] pdf = await _converter.ConvertAsync(doc, ct);
    return File(pdf, "application/pdf");
}
```

### Migration Path

1. **Low-medium traffic**: Replace `ThreadSafeConverter` with `AsyncThreadSafeConverter`
2. **High traffic**: Replace with `AsyncConverterPool` (poolSize = 4-8)
3. **Background jobs**: Use `ConverterPool` or `AsyncConverterPool`

## Key Files for Common Tasks

- **Adding new wkhtmltopdf settings**: Add property to relevant class in Document/ folder, decorate with WkhtmltoxSettingAttribute
- **Modifying conversion logic**: StandardConverter.cs (Convert method and event handlers)
- **Thread synchronization changes**: ThreadSafeConverter.cs, AsyncThreadSafeConverter.cs
- **Parallel processing**: ConverterPool.cs, AsyncConverterPool.cs
- **Native binding changes**: WkhtmltoxBindings.cs
- **Deployment logic**: *Deployment.cs files
- **IIS/AppDomain handling**: RemotingToolset.cs, NestingToolset.cs
