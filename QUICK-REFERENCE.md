# Quick Reference - Threading Solutions

## At a Glance

| Implementation | Throughput | Thread Pool | Memory | Use Case |
|----------------|------------|-------------|--------|----------|
| ThreadSafeConverter (current) | ⚠️ Low | ❌ Blocks | ✅ Low | Legacy only |
| AsyncThreadSafeConverter | ⚠️ Low | ✅ Async | ✅ Low (150MB) | Very low traffic |
| ConverterPool | ✅ High | ❌ Blocks | ⚠️ High (600MB+) | Background jobs |
| AsyncConverterPool | ✅ High | ✅ Async | ⚠️ High (600MB+) | High memory servers |
| **OptimizedAsyncConverterPool** | ✅ High | ✅ Async | ✅ **Adaptive (150MB-600MB)** | **Most Web APIs** ⭐ |

## Code Snippets

### Option 1: Drop-in Async (Low Traffic)
```csharp
// Replace ThreadSafeConverter with AsyncThreadSafeConverter
IConverterAsync converter = new AsyncThreadSafeConverter(
    new RemotingToolset<PdfToolset>(
        new Win64EmbeddedDeployment(new TempFolderDeployment())));

byte[] pdf = await converter.ConvertAsync(document);
```

### Option 2: Memory-Optimized Pool (RECOMMENDED for Most Web APIs) ⭐
```csharp
// ASP.NET Core Startup.cs
services.AddSingleton<IConverterAsync>(sp =>
    new OptimizedAsyncConverterPool(
        toolsetFactory: () => new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(new TempFolderDeployment())),
        maxPoolSize: 4,        // 600MB peak
        minPoolSize: 1,        // 150MB baseline
        converterIdleTimeout: TimeSpan.FromMinutes(5))); // Auto-cleanup

// Controller
byte[] pdf = await _converter.ConvertAsync(document, cancellationToken);
```

### Option 3: Async Pool (High Memory Servers)
```csharp
// ASP.NET Core Startup.cs
services.AddSingleton<IConverterAsync>(sp =>
    new AsyncConverterPool(
        toolsetFactory: () => new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(new TempFolderDeployment())),
        poolSize: 4));

// Controller
byte[] pdf = await _converter.ConvertAsync(document, cancellationToken);
```

### Option 4: Sync Pool (Background Jobs)
```csharp
var pool = new ConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(
        new Win64EmbeddedDeployment(new TempFolderDeployment())),
    poolSize: Environment.ProcessorCount);

// Use in Parallel.ForEach or similar
byte[] pdf = pool.Convert(document);
```

## Pool Size Guidelines

| Server Type | Recommended Config |
|-------------|-------------------|
| Small VM (1-2 cores, <2GB RAM) | OptimizedAsyncConverterPool (max: 2, min: 1) |
| Medium VM (4 cores, 2-4GB RAM) | OptimizedAsyncConverterPool (max: 4, min: 1) ⭐ |
| Large VM (8+ cores, >4GB RAM) | AsyncConverterPool (pool: 4-8) OR Optimized (max: 8, min: 2) |
| Background processor | ConverterPool (pool: CPU count) |
| Shared hosting | OptimizedAsyncConverterPool (max: 2, min: 1) |

## Performance Numbers

**Scenario**: 20 concurrent requests, 3 seconds per conversion

| Solution | Time | Speedup |
|----------|------|---------|
| ThreadSafeConverter | 60s | 1x |
| AsyncThreadSafeConverter | 60s | 1x* |
| AsyncConverterPool (N=4) | 15s | 4x |
| AsyncConverterPool (N=8) | 8s | 7.5x |

*\*Same throughput, but prevents thread pool starvation*

## Files to Add

```xml
<!-- Add to TuesPechkin.csproj -->
<Compile Include="IConverterAsync.cs" />
<Compile Include="AsyncThreadSafeConverter.cs" />
<Compile Include="ConverterPool.cs" />
```

## Decision Tree

```
Start
  │
  ├─ Web Application?
  │   ├─ Yes → Traffic < 50 req/min?
  │   │        ├─ Yes → AsyncThreadSafeConverter
  │   │        └─ No → AsyncConverterPool (poolSize: 4-8)
  │   │
  │   └─ No → Background jobs?
  │            ├─ Yes → ConverterPool (poolSize: CPU count)
  │            └─ No → StandardConverter
```

## Common Issues & Fixes

| Problem | Solution |
|---------|----------|
| Thread pool exhaustion | Use AsyncThreadSafeConverter or AsyncConverterPool |
| Slow response times | Use ConverterPool or AsyncConverterPool |
| Out of memory | Reduce pool size or use AsyncThreadSafeConverter |
| Conversions timeout | Increase pool size or check server resources |
| .NET 2.0 compatibility | Keep async classes in separate assembly |

## Next Steps

1. Read `THREADING-IMPROVEMENTS-SUMMARY.md` for full details
2. Check `THREADING-USAGE-EXAMPLES.md` for code samples
3. Add files to project and choose implementation
4. Load test in staging before production deployment
