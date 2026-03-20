# Memory Optimization Guide for Web API

## Problem: Memory Usage with Converter Pools

Each converter instance uses **~100-200MB** of memory because it loads wkhtmltox.dll and related resources.

### Memory Calculation
- **AsyncConverterPool (poolSize=4)**: 4 × 150MB = **~600MB**
- **AsyncConverterPool (poolSize=8)**: 8 × 150MB = **~1.2GB**
- **Plus**: Your application's base memory usage
- **Result**: Can cause memory pressure in shared hosting or low-memory environments

## Solutions (From Best to Simplest)

### Solution 1: OptimizedAsyncConverterPool ⭐ RECOMMENDED

**What it does**:
- Creates converters **on-demand** (lazy initialization)
- Automatically **disposes idle converters** after timeout
- Keeps minimum pool size for performance
- Adapts to actual load

**Memory usage**:
- **Light load**: Only minPoolSize converters (1-2) = **~150-300MB**
- **Heavy load**: Up to maxPoolSize converters (4-8) = **~600MB-1.2GB**
- **After load**: Automatically shrinks back to minPoolSize

**Example**:
```csharp
// ASP.NET Core Startup.cs
services.AddSingleton<IConverterAsync>(sp =>
    new OptimizedAsyncConverterPool(
        toolsetFactory: () => new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(new TempFolderDeployment())),
        maxPoolSize: 4,        // Max 4 converters (600MB max)
        minPoolSize: 1,        // Keep 1 alive always (150MB baseline)
        converterIdleTimeout: TimeSpan.FromMinutes(5))); // Dispose after 5 min idle
```

**Best for**:
- Variable load (busy during business hours, quiet at night)
- Memory-constrained environments
- Shared hosting

---

### Solution 2: Smaller Pool Size

**What it does**: Simply reduce the pool size

**Example**:
```csharp
// Instead of poolSize: 4 (600MB)
services.AddSingleton<IConverterAsync>(sp =>
    new AsyncConverterPool(
        toolsetFactory: () => new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(new TempFolderDeployment())),
        poolSize: 2));  // Only 2 converters = ~300MB
```

**Trade-offs**:
- ✅ **Lower memory**: 2 × 150MB = ~300MB
- ⚠️ **Lower throughput**: 2x instead of 4x
- ⚠️ **Longer waits**: More requests queued

**Best for**:
- Low-to-medium traffic
- Tight memory budgets
- Acceptable response time SLAs

---

### Solution 3: AsyncThreadSafeConverter (Single Instance)

**What it does**: Use single async converter (no pool)

**Example**:
```csharp
services.AddSingleton<IConverterAsync>(sp =>
    new AsyncThreadSafeConverter(
        new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(new TempFolderDeployment()))));
```

**Memory usage**: Only **~150MB** (one converter)

**Trade-offs**:
- ✅ **Minimal memory**: ~150MB total
- ✅ **No thread pool blocking**: Async API frees threads
- ❌ **Serialized**: All conversions one-at-a-time
- ❌ **Slower**: Same speed as original ThreadSafeConverter

**Best for**:
- Very low traffic (<20 PDFs/hour)
- Extreme memory constraints
- Non-critical workloads

---

### Solution 4: Request Queuing with Limits

**What it does**: Limit concurrent conversions in your Web API

**Example**:
```csharp
public class PdfController : ControllerBase
{
    private readonly IConverterAsync _converter;
    private static readonly SemaphoreSlim _requestLimit = new SemaphoreSlim(2, 2);

    [HttpGet("generate")]
    public async Task<IActionResult> Generate(CancellationToken ct)
    {
        // Limit to 2 concurrent PDF generations
        if (!await _requestLimit.WaitAsync(0, ct)) // Don't wait, fail fast
        {
            return StatusCode(429, "Too many concurrent PDF requests. Try again later.");
        }

        try
        {
            var doc = new HtmlToPdfDocument { ... };
            byte[] pdf = await _converter.ConvertAsync(doc, ct);
            return File(pdf, "application/pdf");
        }
        finally
        {
            _requestLimit.Release();
        }
    }
}
```

**Benefits**:
- ✅ **Controls load**: Prevents memory spikes
- ✅ **Fast failures**: Returns 429 instead of queuing
- ✅ **Works with any converter**: Can use with pool or single instance

**Best for**:
- Unpredictable traffic spikes
- Protecting backend from overload
- When you control the client

---

## Recommended Configurations by Environment

### Small VPS / Shared Hosting (2GB RAM)
```csharp
// Option 1: Optimized pool (best)
new OptimizedAsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    maxPoolSize: 2,
    minPoolSize: 1,
    converterIdleTimeout: TimeSpan.FromMinutes(3))

// Option 2: Single async converter
new AsyncThreadSafeConverter(...)

// Memory: 150-300MB peak
```

### Medium Server (4GB RAM)
```csharp
new OptimizedAsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    maxPoolSize: 4,
    minPoolSize: 1,
    converterIdleTimeout: TimeSpan.FromMinutes(5))

// Memory: 150MB baseline, 600MB peak
```

### Large Server (8GB+ RAM)
```csharp
new AsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    poolSize: 4)

// OR for high traffic:
new OptimizedAsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    maxPoolSize: 8,
    minPoolSize: 2,
    converterIdleTimeout: TimeSpan.FromMinutes(10))

// Memory: 600MB-1.2GB
```

### Azure App Service / AWS Elastic Beanstalk
```csharp
// Read pool size from configuration
var maxPoolSize = Configuration.GetValue<int>("PdfConverter:MaxPoolSize", 4);
var minPoolSize = Configuration.GetValue<int>("PdfConverter:MinPoolSize", 1);

new OptimizedAsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    maxPoolSize: maxPoolSize,
    minPoolSize: minPoolSize,
    converterIdleTimeout: TimeSpan.FromMinutes(5))
```

**appsettings.json**:
```json
{
  "PdfConverter": {
    "MaxPoolSize": 4,
    "MinPoolSize": 1,
    "IdleTimeoutMinutes": 5
  }
}
```

---

## Advanced: Dynamic Pool Sizing

Adjust pool size based on available memory:

```csharp
public static class ConverterPoolFactory
{
    public static IConverterAsync CreateOptimalPool(
        Func<IToolset> toolsetFactory)
    {
        // Get available memory
        var memoryInfo = GC.GetGCMemoryInfo();
        var availableMemoryGB = memoryInfo.TotalAvailableMemoryBytes / 1024.0 / 1024.0 / 1024.0;

        int maxPoolSize;
        int minPoolSize;

        if (availableMemoryGB < 2)
        {
            // Low memory: 1-2 converters
            maxPoolSize = 2;
            minPoolSize = 1;
        }
        else if (availableMemoryGB < 4)
        {
            // Medium memory: 2-4 converters
            maxPoolSize = 4;
            minPoolSize = 1;
        }
        else
        {
            // High memory: 4-8 converters
            maxPoolSize = 8;
            minPoolSize = 2;
        }

        Tracer.Trace(string.Format(
            "Creating pool based on {0:F1}GB available memory: min={1}, max={2}",
            availableMemoryGB, minPoolSize, maxPoolSize));

        return new OptimizedAsyncConverterPool(
            toolsetFactory,
            maxPoolSize: maxPoolSize,
            minPoolSize: minPoolSize,
            converterIdleTimeout: TimeSpan.FromMinutes(5));
    }
}

// Usage in Startup.cs
services.AddSingleton<IConverterAsync>(sp =>
    ConverterPoolFactory.CreateOptimalPool(
        () => new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(new TempFolderDeployment()))));
```

---

## Monitoring Pool Health

### Track Pool Statistics
```csharp
[ApiController]
[Route("api/[controller]")]
public class DiagnosticsController : ControllerBase
{
    private readonly OptimizedAsyncConverterPool _pool;

    public DiagnosticsController(IConverterAsync converter)
    {
        _pool = converter as OptimizedAsyncConverterPool;
    }

    [HttpGet("pool-status")]
    public IActionResult GetPoolStatus()
    {
        if (_pool == null)
        {
            return Ok(new { type = "Not using OptimizedAsyncConverterPool" });
        }

        var stats = _pool.GetStatistics();
        return Ok(new
        {
            currentConverters = stats.CurrentConverterCount,
            available = stats.AvailableConverters,
            maxPoolSize = stats.MaxPoolSize,
            minPoolSize = stats.MinPoolSize,
            availableSlots = stats.AvailableSlots,
            utilizationPercent = (stats.CurrentConverterCount * 100.0 / stats.MaxPoolSize)
        });
    }
}
```

### Application Insights / Logging
```csharp
public class PdfController : ControllerBase
{
    private readonly IConverterAsync _converter;
    private readonly ILogger<PdfController> _logger;

    [HttpGet("generate")]
    public async Task<IActionResult> Generate(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long memoryBefore = GC.GetTotalMemory(false);

        try
        {
            var doc = new HtmlToPdfDocument { ... };
            byte[] pdf = await _converter.ConvertAsync(doc, ct);

            long memoryAfter = GC.GetTotalMemory(false);
            sw.Stop();

            _logger.LogInformation(
                "PDF generated: {Size}KB, Duration: {Duration}ms, Memory: {MemoryDelta}MB",
                pdf.Length / 1024,
                sw.ElapsedMilliseconds,
                (memoryAfter - memoryBefore) / 1024.0 / 1024.0);

            return File(pdf, "application/pdf");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "PDF generation failed after {Duration}ms",
                sw.ElapsedMilliseconds);
            throw;
        }
    }
}
```

---

## Memory Pressure Detection

React to memory pressure by throttling requests:

```csharp
public class MemoryPressureMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger _logger;
    private const long MEMORY_THRESHOLD_BYTES = 1L * 1024 * 1024 * 1024; // 1GB

    public MemoryPressureMiddleware(RequestDelegate next, ILogger<MemoryPressureMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Only check for PDF generation endpoints
        if (context.Request.Path.StartsWithSegments("/api/pdf"))
        {
            var memoryInfo = GC.GetGCMemoryInfo();
            var usedMemory = memoryInfo.HeapSizeBytes;

            if (usedMemory > MEMORY_THRESHOLD_BYTES)
            {
                _logger.LogWarning(
                    "Memory pressure detected: {UsedGB}GB used, rejecting request",
                    usedMemory / 1024.0 / 1024.0 / 1024.0);

                context.Response.StatusCode = 503;
                await context.Response.WriteAsync("Server is under memory pressure. Please try again later.");
                return;
            }
        }

        await _next(context);
    }
}

// In Startup.cs
app.UseMiddleware<MemoryPressureMiddleware>();
```

---

## Best Practices Summary

### For Low Memory Environments
1. ✅ Use **OptimizedAsyncConverterPool** with `minPoolSize: 1, maxPoolSize: 2`
2. ✅ Set **short idle timeout** (3-5 minutes)
3. ✅ Add **request throttling** (max 2 concurrent)
4. ✅ Monitor memory usage
5. ✅ Consider **scaling horizontally** instead of bigger pools

### For Medium Memory Environments
1. ✅ Use **OptimizedAsyncConverterPool** with `minPoolSize: 1, maxPoolSize: 4`
2. ✅ Set **reasonable idle timeout** (5-10 minutes)
3. ✅ Monitor pool utilization
4. ✅ Adjust based on actual traffic patterns

### For High Memory Environments
1. ✅ Use **AsyncConverterPool** with `poolSize: 4-8`
2. ✅ Or use **OptimizedAsyncConverterPool** with `minPoolSize: 2, maxPoolSize: 8`
3. ✅ Focus on throughput over memory optimization

---

## Configuration Comparison

| Configuration | Memory (Idle) | Memory (Peak) | Throughput | Best For |
|---------------|---------------|---------------|------------|----------|
| AsyncThreadSafeConverter | 150MB | 150MB | 1x | Very low traffic |
| Optimized (1-2) | 150MB | 300MB | 2x | Low memory |
| Optimized (1-4) | 150MB | 600MB | 4x | Variable load ⭐ |
| AsyncPool (2) | 300MB | 300MB | 2x | Consistent low traffic |
| AsyncPool (4) | 600MB | 600MB | 4x | High traffic |
| Optimized (2-8) | 300MB | 1.2GB | 8x | High traffic, variable |

---

## Testing Memory Usage

### Test Script
```csharp
// Load test with memory monitoring
public class MemoryLoadTest
{
    [Fact]
    public async Task LoadTest_MonitorsMemoryUsage()
    {
        var pool = new OptimizedAsyncConverterPool(
            toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
            maxPoolSize: 4,
            minPoolSize: 1,
            converterIdleTimeout: TimeSpan.FromSeconds(30));

        long memoryBefore = GC.GetTotalMemory(true);
        var stats = pool.GetStatistics();
        Console.WriteLine($"Before: {memoryBefore / 1024 / 1024}MB, Converters: {stats}");

        // Simulate load
        var tasks = Enumerable.Range(0, 20)
            .Select(async i =>
            {
                var doc = new HtmlToPdfDocument("<h1>Test</h1>");
                return await pool.ConvertAsync(doc);
            })
            .ToArray();

        await Task.WhenAll(tasks);

        long memoryPeak = GC.GetTotalMemory(false);
        stats = pool.GetStatistics();
        Console.WriteLine($"Peak: {memoryPeak / 1024 / 1024}MB, Converters: {stats}");

        // Wait for cleanup
        await Task.Delay(TimeSpan.FromSeconds(35));
        GC.Collect();

        long memoryAfter = GC.GetTotalMemory(true);
        stats = pool.GetStatistics();
        Console.WriteLine($"After cleanup: {memoryAfter / 1024 / 1024}MB, Converters: {stats}");

        // Assert memory was reclaimed
        Assert.True(memoryAfter < memoryPeak);
    }
}
```

---

## Quick Decision Guide

**Choose OptimizedAsyncConverterPool if**:
- ✅ You have variable traffic patterns
- ✅ Memory is limited (<4GB available)
- ✅ You want automatic resource management

**Choose AsyncConverterPool if**:
- ✅ You have consistent high traffic
- ✅ Memory is not a constraint (>4GB available)
- ✅ You want maximum throughput

**Choose AsyncThreadSafeConverter if**:
- ✅ You have very low traffic (<20 PDFs/hour)
- ✅ Memory is extremely limited (<2GB)
- ✅ Response time is not critical

---

## Next Steps

1. **Start conservative**: Use OptimizedAsyncConverterPool with small limits
2. **Monitor**: Track memory usage and pool utilization
3. **Adjust**: Increase limits if you have headroom
4. **Scale horizontally**: If single server limits are hit, add more servers

For implementation examples, see `MEMORY-OPTIMIZATION-EXAMPLES.md`
