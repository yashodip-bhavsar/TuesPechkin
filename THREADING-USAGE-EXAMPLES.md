# Threading Solutions - Usage Examples

## Example 1: AsyncThreadSafeConverter (ASP.NET MVC/Web API)

**Best for**: Low-to-medium traffic web applications where you want better thread pool utilization but don't need parallel processing.

### ASP.NET MVC Controller

```csharp
using System.Threading.Tasks;
using System.Web.Mvc;
using TuesPechkin;

public class PdfController : Controller
{
    // Static singleton - create ONCE per application
    private static readonly IConverterAsync _converter = new AsyncThreadSafeConverter(
        new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(
                new TempFolderDeployment())));

    public async Task<ActionResult> GeneratePdf(int reportId)
    {
        var document = new HtmlToPdfDocument
        {
            GlobalSettings = { DocumentTitle = "Report" },
            Objects =
            {
                new ObjectSettings { PageUrl = $"https://myapp.com/report/{reportId}" }
            }
        };

        // Async conversion - doesn't block thread pool threads
        byte[] pdf = await _converter.ConvertAsync(document);

        return File(pdf, "application/pdf", "report.pdf");
    }
}
```

### ASP.NET Core Controller

```csharp
using Microsoft.AspNetCore.Mvc;
using System.Threading;
using System.Threading.Tasks;
using TuesPechkin;

[ApiController]
[Route("api/[controller]")]
public class PdfController : ControllerBase
{
    private readonly IConverterAsync _converter;

    // Injected as singleton in Startup.cs
    public PdfController(IConverterAsync converter)
    {
        _converter = converter;
    }

    [HttpGet("generate/{reportId}")]
    public async Task<IActionResult> GeneratePdf(int reportId, CancellationToken cancellationToken)
    {
        var document = new HtmlToPdfDocument
        {
            GlobalSettings = { DocumentTitle = "Report" },
            Objects =
            {
                new ObjectSettings { HtmlText = $"<h1>Report {reportId}</h1>" }
            }
        };

        try
        {
            byte[] pdf = await _converter.ConvertAsync(document, cancellationToken);
            return File(pdf, "application/pdf", $"report-{reportId}.pdf");
        }
        catch (OperationCanceledException)
        {
            return StatusCode(499); // Client closed request
        }
    }
}
```

### ASP.NET Core Startup.cs

```csharp
public void ConfigureServices(IServiceCollection services)
{
    // Register as singleton
    services.AddSingleton<IConverterAsync>(sp =>
    {
        return new AsyncThreadSafeConverter(
            new RemotingToolset<PdfToolset>(
                new Win64EmbeddedDeployment(
                    new TempFolderDeployment())));
    });

    services.AddControllers();
}
```

---

## Example 2: AsyncConverterPool (High-Traffic ASP.NET)

**Best for**: High-traffic web applications that need parallel processing AND thread pool efficiency.

### ASP.NET Core with Dependency Injection

```csharp
// Startup.cs
public void ConfigureServices(IServiceCollection services)
{
    // Register pool as singleton with 4 parallel converters
    services.AddSingleton<IConverterAsync>(sp =>
    {
        int poolSize = 4; // Adjust based on server capacity

        return new AsyncConverterPool(
            toolsetFactory: () => new RemotingToolset<PdfToolset>(
                new Win64EmbeddedDeployment(
                    new TempFolderDeployment())),
            poolSize: poolSize);
    });

    services.AddControllers();
}

// Controller.cs
[ApiController]
[Route("api/[controller]")]
public class ReportController : ControllerBase
{
    private readonly IConverterAsync _converterPool;
    private readonly ILogger<ReportController> _logger;

    public ReportController(IConverterAsync converterPool, ILogger<ReportController> logger)
    {
        _converterPool = converterPool;
        _logger = logger;
    }

    [HttpPost("batch")]
    public async Task<IActionResult> GenerateBatchReports([FromBody] int[] reportIds, CancellationToken cancellationToken)
    {
        var tasks = reportIds.Select(id => GenerateSingleReport(id, cancellationToken));

        // All reports can process in parallel (up to pool size)
        byte[][] pdfs = await Task.WhenAll(tasks);

        _logger.LogInformation($"Generated {pdfs.Length} reports");

        // Return as zip file or individual files
        return Ok(new { count = pdfs.Length });
    }

    private async Task<byte[]> GenerateSingleReport(int reportId, CancellationToken cancellationToken)
    {
        var document = new HtmlToPdfDocument
        {
            Objects = { new ObjectSettings { HtmlText = $"<h1>Report {reportId}</h1>" } }
        };

        return await _converterPool.ConvertAsync(document, cancellationToken);
    }
}
```

---

## Example 3: ConverterPool (Synchronous High-Throughput)

**Best for**: Background job processors, Windows Services, or console applications with high throughput needs.

### Background Job Processor

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using TuesPechkin;

public class PdfGenerationService
{
    private readonly ConverterPool _converterPool;

    public PdfGenerationService()
    {
        // Create pool with CPU count converters
        _converterPool = new ConverterPool(
            toolsetFactory: () => new RemotingToolset<PdfToolset>(
                new Win64EmbeddedDeployment(
                    new TempFolderDeployment())),
            poolSize: Environment.ProcessorCount);
    }

    public void ProcessQueue(Queue<PdfJob> jobs)
    {
        // Process jobs in parallel using Parallel.ForEach
        Parallel.ForEach(jobs,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            job =>
            {
                try
                {
                    var document = CreateDocument(job);
                    byte[] pdf = _converterPool.Convert(document);
                    SavePdf(job.OutputPath, pdf);
                    Console.WriteLine($"Generated: {job.OutputPath}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error processing {job.Id}: {ex.Message}");
                }
            });
    }

    private HtmlToPdfDocument CreateDocument(PdfJob job)
    {
        return new HtmlToPdfDocument
        {
            GlobalSettings =
            {
                DocumentTitle = job.Title,
                PaperSize = PaperKind.A4
            },
            Objects =
            {
                new ObjectSettings { HtmlText = job.HtmlContent }
            }
        };
    }

    private void SavePdf(string path, byte[] pdf)
    {
        System.IO.File.WriteAllBytes(path, pdf);
    }

    public void Dispose()
    {
        _converterPool?.Dispose();
    }
}

public class PdfJob
{
    public int Id { get; set; }
    public string Title { get; set; }
    public string HtmlContent { get; set; }
    public string OutputPath { get; set; }
}
```

---

## Example 4: Dynamic Pool Sizing Based on Load

**Best for**: Applications with variable load patterns.

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using TuesPechkin;

public class AdaptiveConverterService
{
    private AsyncConverterPool _pool;
    private readonly object _poolLock = new object();
    private int _currentPoolSize;
    private readonly int _minPoolSize = 2;
    private readonly int _maxPoolSize = 8;

    public AdaptiveConverterService()
    {
        _currentPoolSize = _minPoolSize;
        InitializePool(_currentPoolSize);
    }

    private void InitializePool(int size)
    {
        lock (_poolLock)
        {
            _pool?.Dispose();

            _pool = new AsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(
                    new Win64EmbeddedDeployment(
                        new TempFolderDeployment())),
                poolSize: size);

            Console.WriteLine($"Pool resized to {size} converters");
        }
    }

    public async Task<byte[]> ConvertAsync(IDocument document, CancellationToken cancellationToken = default)
    {
        AsyncConverterPool currentPool;

        lock (_poolLock)
        {
            currentPool = _pool;
        }

        return await currentPool.ConvertAsync(document, cancellationToken);
    }

    // Call this periodically based on metrics
    public void AdjustPoolSize(int queueDepth)
    {
        int targetSize = _minPoolSize;

        if (queueDepth > 20)
            targetSize = _maxPoolSize;
        else if (queueDepth > 10)
            targetSize = 4;
        else if (queueDepth > 5)
            targetSize = 3;

        if (targetSize != _currentPoolSize)
        {
            _currentPoolSize = targetSize;
            InitializePool(targetSize);
        }
    }
}
```

---

## Example 5: With Progress Monitoring

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using TuesPechkin;

public class PdfGeneratorWithProgress
{
    private readonly IConverterAsync _converter;

    public PdfGeneratorWithProgress()
    {
        var converter = new AsyncThreadSafeConverter(
            new RemotingToolset<PdfToolset>(
                new Win64EmbeddedDeployment(
                    new TempFolderDeployment())));

        // Subscribe to events
        converter.Begin += (s, e) => Console.WriteLine($"Starting conversion: {e.Document}");
        converter.PhaseChange += (s, e) => Console.WriteLine($"Phase {e.PhaseNumber}: {e.PhaseDescription}");
        converter.ProgressChange += (s, e) => Console.WriteLine($"Progress: {e.Progress}% - {e.ProgressDescription}");
        converter.Warning += (s, e) => Console.WriteLine($"Warning: {e.WarningMessage}");
        converter.Error += (s, e) => Console.WriteLine($"Error: {e.ErrorMessage}");
        converter.Finish += (s, e) => Console.WriteLine($"Finished: Success={e.Success}");

        _converter = converter;
    }

    public async Task<byte[]> GenerateAsync(string html, CancellationToken cancellationToken)
    {
        var document = new HtmlToPdfDocument(html);
        return await _converter.ConvertAsync(document, cancellationToken);
    }
}
```

---

## Performance Comparison

### Scenario: 20 concurrent requests, each taking 3 seconds to convert

| Implementation | Total Time | Requests/sec | Thread Pool Threads Used |
|----------------|------------|--------------|--------------------------|
| ThreadSafeConverter (current) | 60s | 0.33 | 20 (all blocked) |
| AsyncThreadSafeConverter | 60s | 0.33 | ~1-2 (freed while waiting) |
| ConverterPool (N=4) | 15s | 1.33 | 20 (all blocked) |
| AsyncConverterPool (N=4) | 15s | 1.33 | ~4-5 (freed while waiting) |

---

## Choosing the Right Solution

| Your Scenario | Recommended Solution |
|---------------|---------------------|
| ASP.NET app, low-medium traffic | AsyncThreadSafeConverter |
| ASP.NET app, high traffic | AsyncConverterPool (N=4-8) |
| Background job processor | ConverterPool or AsyncConverterPool |
| Console app, single conversion | StandardConverter |
| Windows Service, continuous processing | ConverterPool |
| Need cancellation support | AsyncThreadSafeConverter or AsyncConverterPool |
| Memory-constrained environment | AsyncThreadSafeConverter (single instance) |
| High-performance server | AsyncConverterPool (N=CPU count) |

---

## Migration Guide

### From ThreadSafeConverter to AsyncThreadSafeConverter

```csharp
// BEFORE
IConverter converter = new ThreadSafeConverter(...);
byte[] pdf = converter.Convert(document); // Blocks thread

// AFTER
IConverterAsync converter = new AsyncThreadSafeConverter(...);
byte[] pdf = await converter.ConvertAsync(document); // Async, frees thread
```

### From ThreadSafeConverter to AsyncConverterPool

```csharp
// BEFORE
private static IConverter _converter = new ThreadSafeConverter(
    new RemotingToolset<PdfToolset>(...));

// AFTER
private static IConverterAsync _converter = new AsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    poolSize: 4);
```

**Note**: The toolset factory is called multiple times (once per pool member), so each converter gets its own isolated instance.
