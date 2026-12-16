# Generic host, command-line tools and Native AOT

Part of the [Lukdrasil.StepUpLogging](../README.md) documentation.

## Generic host and command-line tools

`AddStepUpLogging` works on `Host.CreateApplicationBuilder()` without HTTP (workers, command-line tools). Skip `UseStepUpRequestLogging` there.

- **Start one `Activity` per operation.** The pre-error buffer keys on `Activity.Current.TraceId`. Without one, all events share a `__global__` buffer, and an error flushes what any operation held back.

  ```csharp
  using (new Activity("import-orders").Start())
  {
      await importer.RunAsync();
  }
  ```

- **Set `OTEL_EXPORTER_OTLP_TIMEOUT` low.** Max milliseconds per OTLP export (default `10000`). Host disposal flushes two loggers, so with a silent collector exit takes about twice that. Use `OTEL_EXPORTER_OTLP_TIMEOUT=1000` to exit within seconds (ADR 0036).
- **Turn off the startup summary.** `SerilogStepUp__WriteStartupSummary=false` drops the one `Information` line per command, and its OTLP export when nothing else logs. Unknown keys and no-effect options still warn.
- **A size-limited text file** needs a `Serilog:WriteTo` File sink. `logFilePath` gives compact JSON, daily, 30 files, no size limit. `shared: true` lets several tool processes share one file:

  ```json
  {
    "Serilog": {
      "WriteTo": [
        {
          "Name": "File",
          "Args": {
            "path": "logs/tool-.log",
            "rollingInterval": "Day",
            "fileSizeLimitBytes": 10485760,
            "rollOnFileSizeLimit": true,
            "retainedFileCountLimit": 10,
            "shared": true,
            "outputTemplate": "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}"
          }
        }
      ]
    }
  }
  ```

  Like every `Serilog:WriteTo` sink it is gated by the step-up level (ADR 0005). Works in a native image without a `Using` entry.

## Native AOT

Built with `IsAotCompatible`. Works in apps published with `<PublishAot>true</PublishAot>` (ADR 0035):

- **The `Serilog` section needs no `Using` for the library's own sinks and enrichers.** Native images cannot scan assemblies, so each `ReadFrom.Configuration` call gets the Serilog assemblies the library references (Console, File, Async, OpenTelemetry, the Thread, Environment, Process and OpenTelemetry enrichers, Compact formatting). JIT is unchanged.
- **Formatter and console theme type strings of those packages (and `JsonFormatter` from Serilog core) work in a native image**: `CompactJsonFormatter`, `RenderedCompactJsonFormatter`, `Serilog.Formatting.Json.JsonFormatter` and the `ConsoleTheme`, `AnsiConsoleTheme` and `SystemConsoleTheme` members such as `Serilog.Sinks.SystemConsole.Themes.AnsiConsoleTheme::Code, Serilog.Sinks.Console`. Other packages' type strings (e.g. a `Serilog.Expressions` formatter) need rooting by the app, e.g. `<TrimmerRootAssembly Include="..." />`.
- **Any other config-only sink or enricher must be named in `Serilog:Using`** and its assembly rooted (`<TrimmerRootAssembly Include="..." />`), or configured in code via the `configure` hook. Includes transitive-only packages like `Serilog.Sinks.Debug`, and the config names of `Serilog.Exceptions` and `Serilog.Enrichers.CallStack`, which the native reader skips on purpose. Use the `EnrichWithExceptionDetails` and `EnrichWithCallStack` options instead.
- **The encrypted spool writes through source-generated JSON**, same bytes. `AuditEvent.Data`, `OldValues` and `NewValues` values must be one of `string`, `bool`, `byte`, `short`, `int`, `long`, `uint`, `ulong`, `float`, `double`, `decimal`, `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `JsonElement`, `Dictionary<string, object?>`, `object?[]`, `List<object?>`, `string[]` or `int[]`. Others throw `NotSupportedException` in a native image (JIT falls back to reflection). Pass a DTO as a `JsonElement`: `JsonSerializer.SerializeToElement(dto, MyJsonContext.Default.MyDto)`.
- **`IAuditLogger<T>` needs a reference-type `T`.**

Reflection-based dependencies, with their own trim warnings, that may not fully work in a native image:

- Serilog.Settings.Configuration (the `Serilog` section itself).
- Serilog.Exceptions (`EnrichWithExceptionDetails`).
- Serilog.Enrichers.CallStack (`EnrichWithCallStack`).
- Serilog destructuring (`{@x}` in a message template).
