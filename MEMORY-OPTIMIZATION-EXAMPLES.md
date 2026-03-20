# Memory Optimization - Practical Examples

## Example 1: ASP.NET Core with Memory-Optimized Pool ⭐

### Startup Configuration
```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TuesPechkin;

public class Startup
{
    public void ConfigureServices(IServiceCollection services)
    {
        // Register memory-optimized pool as singleton
        services.AddSingleton<IConverterAsync>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();

            return new OptimizedAsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(
                    new Win64EmbeddedDeployment(new TempFolderDeployment())),
                maxPoolSize: config.GetValue<int>("PdfConverter:MaxPoolSize", 4),
                minPoolSize: config.GetValue<int>("PdfConverter:MinPoolSize", 1),
                converterIdleTimeout: TimeSpan.FromMinutes(
                    config.GetValue<int>("PdfConverter:IdleTimeoutMinutes", 5)));
        });

        services.AddControllers();
    }
}
```

### appsettings.json
```json
{
  "PdfConverter": {
    "MaxPoolSize": 4,
    "MinPoolSize": 1,
    "IdleTimeoutMinutes": 5
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "TuesPechkin": "Debug"
    }
  }
}
```

### appsettings.Production.json (Lower limits for production)
```json
{
  "PdfConverter": {
    "MaxPoolSize": 2,
    "MinPoolSize": 1,
    "IdleTimeoutMinutes": 3
  }
}
```

### Controller with Throttling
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
    private readonly ILogger<PdfController> _logger;

    // Limit concurrent PDF generations to 2
    private static readonly SemaphoreSlim _concurrencyLimit = new SemaphoreSlim(2, 2);

    public PdfController(IConverterAsync converter, ILogger<PdfController> logger)
    {
        _converter = converter;
        _logger = logger;
    }

    [HttpPost("generate")]
    public async Task<IActionResult> GeneratePdf(
        [FromBody] PdfRequest request,
        CancellationToken cancellationToken)
    {
        // Check memory before accepting request
        var memoryInfo = GC.GetGCMemoryInfo();
        var usedMemoryGB = memoryInfo.HeapSizeBytes / 1024.0 / 1024.0 / 1024.0;

        if (usedMemoryGB > 1.5) // If using more than 1.5GB
        {
            _logger.LogWarning("Memory pressure: {UsedGB}GB, rejecting request", usedMemoryGB);
            return StatusCode(503, new { error = "Server is under memory pressure. Please try again later." });
        }

        // Try to acquire slot (non-blocking)
        if (!await _concurrencyLimit.WaitAsync(0, cancellationToken))
        {
            _logger.LogWarning("Too many concurrent requests");
            return StatusCode(429, new { error = "Too many concurrent PDF requests. Please try again in a moment." });
        }

        try
        {
            _logger.LogInformation("Starting PDF generation for: {Title}", request.Title);

            var document = new HtmlToPdfDocument
            {
                GlobalSettings =
                {
                    DocumentTitle = request.Title,
                    PaperSize = PechkinPaperSize.A4
                },
                Objects =
                {
                    new ObjectSettings { HtmlText = request.HtmlContent }
                }
            };

            byte[] pdf = await _converter.ConvertAsync(document, cancellationToken);

            _logger.LogInformation("PDF generated successfully: {Size}KB", pdf.Length / 1024);

            return File(pdf, "application/pdf", $"{request.Title}.pdf");
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("PDF generation cancelled");
            return StatusCode(499); // Client closed request
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "PDF generation failed");
            return StatusCode(500, new { error = "PDF generation failed", details = ex.Message });
        }
        finally
        {
            _concurrencyLimit.Release();
        }
    }

    [HttpGet("health")]
    public IActionResult GetHealth()
    {
        var memoryInfo = GC.GetGCMemoryInfo();
        var pool = _converter as OptimizedAsyncConverterPool;

        var health = new
        {
            status = "healthy",
            memory = new
            {
                usedMB = memoryInfo.HeapSizeBytes / 1024.0 / 1024.0,
                totalMB = memoryInfo.TotalAvailableMemoryBytes / 1024.0 / 1024.0
            },
            pool = pool?.GetStatistics().ToString() ?? "Not using OptimizedAsyncConverterPool"
        };

        return Ok(health);
    }
}

public class PdfRequest
{
    public string Title { get; set; }
    public string HtmlContent { get; set; }
}
```

---

## Example 2: Minimal Memory Configuration (Shared Hosting)

For environments with <2GB available RAM:

```csharp
// Startup.cs
public void ConfigureServices(IServiceCollection services)
{
    // OPTION 1: Single async converter (150MB)
    services.AddSingleton<IConverterAsync>(sp =>
        new AsyncThreadSafeConverter(
            new RemotingToolset<PdfToolset>(
                new Win64EmbeddedDeployment(new TempFolderDeployment()))));

    // OR OPTION 2: Small optimized pool (150-300MB)
    services.AddSingleton<IConverterAsync>(sp =>
        new OptimizedAsyncConverterPool(
            toolsetFactory: () => new RemotingToolset<PdfToolset>(
                new Win64EmbeddedDeployment(new TempFolderDeployment())),
            maxPoolSize: 2,
            minPoolSize: 1,
            converterIdleTimeout: TimeSpan.FromMinutes(3)));

    services.AddControllers();
}
```

```csharp
// Controller with strict limits
[ApiController]
[Route("api/[controller]")]
public class PdfController : ControllerBase
{
    private readonly IConverterAsync _converter;
    private static readonly SemaphoreSlim _limit = new SemaphoreSlim(1, 1); // Only 1 at a time!

    [HttpPost("generate")]
    public async Task<IActionResult> GeneratePdf(
        [FromBody] PdfRequest request,
        CancellationToken ct)
    {
        // Only allow 1 concurrent PDF generation
        if (!await _limit.WaitAsync(TimeSpan.FromSeconds(1), ct))
        {
            return StatusCode(429, "PDF service is busy. Please try again.");
        }

        try
        {
            var doc = new HtmlToPdfDocument { Objects = { new ObjectSettings { HtmlText = request.HtmlContent } } };
            byte[] pdf = await _converter.ConvertAsync(doc, ct);
            return File(pdf, "application/pdf");
        }
        finally
        {
            _limit.Release();
        }
    }
}
```

---

## Example 3: Dynamic Sizing Based on Environment

```csharp
public static class ConverterServiceExtensions
{
    public static IServiceCollection AddPdfConverter(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<IConverterAsync>(sp =>
        {
            var logger = sp.GetRequiredService<ILogger<OptimizedAsyncConverterPool>>();

            // Get available memory
            var memoryInfo = GC.GetGCMemoryInfo();
            var availableMemoryGB = memoryInfo.TotalAvailableMemoryBytes / 1024.0 / 1024.0 / 1024.0;

            int maxPoolSize, minPoolSize;

            if (availableMemoryGB < 2)
            {
                // Very low memory: 1-2 converters max
                maxPoolSize = 2;
                minPoolSize = 1;
                logger.LogWarning(
                    "Low memory environment detected ({MemoryGB}GB). Using small pool: {Min}-{Max}",
                    availableMemoryGB, minPoolSize, maxPoolSize);
            }
            else if (availableMemoryGB < 4)
            {
                // Medium memory: 2-4 converters
                maxPoolSize = 4;
                minPoolSize = 1;
                logger.LogInformation(
                    "Medium memory environment ({MemoryGB}GB). Using pool: {Min}-{Max}",
                    availableMemoryGB, minPoolSize, maxPoolSize);
            }
            else
            {
                // High memory: 4-8 converters
                maxPoolSize = 8;
                minPoolSize = 2;
                logger.LogInformation(
                    "High memory environment ({MemoryGB}GB). Using pool: {Min}-{Max}",
                    availableMemoryGB, minPoolSize, maxPoolSize);
            }

            // Allow config override
            maxPoolSize = configuration.GetValue("PdfConverter:MaxPoolSize", maxPoolSize);
            minPoolSize = configuration.GetValue("PdfConverter:MinPoolSize", minPoolSize);

            return new OptimizedAsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(
                    new Win64EmbeddedDeployment(new TempFolderDeployment())),
                maxPoolSize: maxPoolSize,
                minPoolSize: minPoolSize,
                converterIdleTimeout: TimeSpan.FromMinutes(5));
        });

        return services;
    }
}

// Usage in Startup.cs
public void ConfigureServices(IServiceCollection services)
{
    services.AddPdfConverter(Configuration);
    services.AddControllers();
}
```

---

## Example 4: Batch Processing with Memory Management

For scenarios where you need to process many PDFs:

```csharp
[ApiController]
[Route("api/[controller]")]
public class BatchPdfController : ControllerBase
{
    private readonly IConverterAsync _converter;
    private readonly ILogger<BatchPdfController> _logger;

    [HttpPost("batch")]
    public async Task<IActionResult> GenerateBatch(
        [FromBody] List<PdfRequest> requests,
        CancellationToken ct)
    {
        if (requests.Count > 20)
        {
            return BadRequest("Maximum 20 PDFs per batch");
        }

        var results = new List<BatchResult>();

        // Process in chunks to avoid memory spikes
        const int chunkSize = 4; // Process 4 at a time
        for (int i = 0; i < requests.Count; i += chunkSize)
        {
            var chunk = requests.Skip(i).Take(chunkSize);

            // Process chunk in parallel
            var chunkTasks = chunk.Select(async (request, index) =>
            {
                try
                {
                    _logger.LogInformation("Processing PDF {Index}/{Total}: {Title}",
                        i + index + 1, requests.Count, request.Title);

                    var doc = new HtmlToPdfDocument
                    {
                        Objects = { new ObjectSettings { HtmlText = request.HtmlContent } }
                    };

                    byte[] pdf = await _converter.ConvertAsync(doc, ct);

                    return new BatchResult
                    {
                        Index = i + index,
                        Title = request.Title,
                        Success = true,
                        PdfBase64 = Convert.ToBase64String(pdf)
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to generate PDF: {Title}", request.Title);
                    return new BatchResult
                    {
                        Index = i + index,
                        Title = request.Title,
                        Success = false,
                        Error = ex.Message
                    };
                }
            }).ToArray();

            var chunkResults = await Task.WhenAll(chunkTasks);
            results.AddRange(chunkResults);

            // Give GC a chance to clean up between chunks
            if (i + chunkSize < requests.Count)
            {
                GC.Collect(0, GCCollectionMode.Optimized);
                await Task.Delay(100, ct); // Brief pause
            }
        }

        return Ok(new
        {
            total = requests.Count,
            successful = results.Count(r => r.Success),
            failed = results.Count(r => !r.Success),
            results = results
        });
    }
}

public class BatchResult
{
    public int Index { get; set; }
    public string Title { get; set; }
    public bool Success { get; set; }
    public string PdfBase64 { get; set; }
    public string Error { get; set; }
}
```

---

## Example 5: Monitoring and Alerting

```csharp
// Background service to monitor pool health
public class PoolMonitoringService : BackgroundService
{
    private readonly IConverterAsync _converter;
    private readonly ILogger<PoolMonitoringService> _logger;

    public PoolMonitoringService(
        IConverterAsync converter,
        ILogger<PoolMonitoringService> logger)
    {
        _converter = converter;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pool = _converter as OptimizedAsyncConverterPool;
        if (pool == null)
        {
            _logger.LogWarning("Not using OptimizedAsyncConverterPool, monitoring disabled");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var stats = pool.GetStatistics();
                var memoryInfo = GC.GetGCMemoryInfo();
                var memoryUsedMB = memoryInfo.HeapSizeBytes / 1024.0 / 1024.0;

                _logger.LogInformation(
                    "Pool status: {Stats}, Memory: {MemoryMB}MB",
                    stats.ToString(),
                    memoryUsedMB);

                // Alert if pool is fully utilized
                if (stats.AvailableSlots == 0)
                {
                    _logger.LogWarning("Pool is fully utilized - consider increasing maxPoolSize");
                }

                // Alert if memory is high
                if (memoryUsedMB > 1500)
                {
                    _logger.LogWarning("High memory usage: {MemoryMB}MB", memoryUsedMB);
                }

                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in pool monitoring");
            }
        }
    }
}

// Register in Startup.cs
public void ConfigureServices(IServiceCollection services)
{
    services.AddPdfConverter(Configuration);
    services.AddHostedService<PoolMonitoringService>();
    services.AddControllers();
}
```

---

## Example 6: Azure App Service Configuration

```csharp
// Program.cs
public class Program
{
    public static void Main(string[] args)
    {
        CreateHostBuilder(args).Build().Run();
    }

    public static IHostBuilder CreateHostBuilder(string[] args) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureWebHostDefaults(webBuilder =>
            {
                webBuilder.UseStartup<Startup>();

                // Configure Kestrel limits for Azure
                webBuilder.ConfigureKestrel(options =>
                {
                    options.Limits.MaxConcurrentConnections = 100;
                    options.Limits.MaxConcurrentUpgradedConnections = 100;
                    options.Limits.MaxRequestBodySize = 10 * 1024 * 1024; // 10MB
                });
            });
}
```

```csharp
// Startup.cs optimized for Azure
public void ConfigureServices(IServiceCollection services)
{
    // Read from Azure App Settings
    var maxPoolSize = int.Parse(Environment.GetEnvironmentVariable("PDF_MAX_POOL_SIZE") ?? "4");
    var minPoolSize = int.Parse(Environment.GetEnvironmentVariable("PDF_MIN_POOL_SIZE") ?? "1");

    services.AddSingleton<IConverterAsync>(sp =>
    {
        var logger = sp.GetRequiredService<ILogger<OptimizedAsyncConverterPool>>();

        logger.LogInformation(
            "Initializing PDF converter pool: min={Min}, max={Max}",
            minPoolSize, maxPoolSize);

        return new OptimizedAsyncConverterPool(
            toolsetFactory: () =>
            {
                var deployment = new Win64EmbeddedDeployment(new TempFolderDeployment());
                return new RemotingToolset<PdfToolset>(deployment);
            },
            maxPoolSize: maxPoolSize,
            minPoolSize: minPoolSize,
            converterIdleTimeout: TimeSpan.FromMinutes(5));
    });

    services.AddControllers();
    services.AddApplicationInsightsTelemetry();
}
```

**Azure App Service Settings**:
```
PDF_MAX_POOL_SIZE = 4
PDF_MIN_POOL_SIZE = 1
```

---

## Quick Configuration Cheat Sheet

### Ultra-Low Memory (<2GB)
```csharp
new AsyncThreadSafeConverter(...)
// Memory: ~150MB, Throughput: 1x
```

### Low Memory (2-4GB)
```csharp
new OptimizedAsyncConverterPool(..., maxPoolSize: 2, minPoolSize: 1)
// Memory: 150-300MB, Throughput: 2x
```

### Medium Memory (4-8GB)
```csharp
new OptimizedAsyncConverterPool(..., maxPoolSize: 4, minPoolSize: 1)
// Memory: 150-600MB, Throughput: 4x ⭐ RECOMMENDED
```

### High Memory (>8GB)
```csharp
new AsyncConverterPool(..., poolSize: 4)
// OR
new OptimizedAsyncConverterPool(..., maxPoolSize: 8, minPoolSize: 2)
// Memory: 600MB-1.2GB, Throughput: 4-8x
```

---

## Testing Your Configuration

```csharp
[TestClass]
public class MemoryConfigurationTests
{
    [TestMethod]
    public async Task TestMemoryUnderLoad()
    {
        // Arrange
        var pool = new OptimizedAsyncConverterPool(
            toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
            maxPoolSize: 4,
            minPoolSize: 1,
            converterIdleTimeout: TimeSpan.FromSeconds(5));

        long memoryBefore = GC.GetTotalMemory(true);
        Console.WriteLine($"Memory before: {memoryBefore / 1024 / 1024}MB");

        // Act - Generate 20 PDFs
        var tasks = Enumerable.Range(0, 20)
            .Select(i => pool.ConvertAsync(new HtmlToPdfDocument($"<h1>Test {i}</h1>")))
            .ToArray();

        await Task.WhenAll(tasks);

        long memoryPeak = GC.GetTotalMemory(false);
        var stats = pool.GetStatistics();
        Console.WriteLine($"Memory peak: {memoryPeak / 1024 / 1024}MB");
        Console.WriteLine($"Pool status: {stats}");

        // Wait for idle cleanup
        await Task.Delay(TimeSpan.FromSeconds(10));
        GC.Collect();

        long memoryAfter = GC.GetTotalMemory(true);
        stats = pool.GetStatistics();
        Console.WriteLine($"Memory after cleanup: {memoryAfter / 1024 / 1024}MB");
        Console.WriteLine($"Pool status: {stats}");

        // Assert
        Assert.IsTrue(stats.CurrentConverterCount <= 1, "Should cleanup to minPoolSize");
        Assert.IsTrue(memoryAfter < memoryPeak * 0.7, "Should reclaim most memory");
    }
}
```

---

For more details, see `MEMORY-OPTIMIZATION-GUIDE.md`
