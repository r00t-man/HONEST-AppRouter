using System.Net;
using System.Net.Http;
using System.Text.Json;

// Тестовое приложение для испытаний маршрутизации: делает один HTTP-запрос
// к сервису определения IP и печатает машиночитаемый результат.
// Имя процесса задаётся именем EXE (TestApp-A, TestApp-B, ...), поэтому правила
// ProxyBridge по имени процесса применяются к каждой копии отдельно.

var label = args.Length > 0 ? args[0] : Path.GetFileNameWithoutExtension(Environment.ProcessPath);
var endpoint = args.Length > 1 ? args[1] : "http://ip-api.com/json/?fields=status,message,query,country,countryCode";

Console.WriteLine($"APP={label}");
Console.WriteLine($"PROCESS={Path.GetFileName(Environment.ProcessPath)}");
Console.WriteLine($"PID={Environment.ProcessId}");

try
{
    using var handler = new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.Zero
    };

    using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    var body = await client.GetStringAsync(endpoint);
    stopwatch.Stop();

    string ip = string.Empty, country = string.Empty, code = string.Empty;

    try
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.TryGetProperty("query", out var query)) ip = query.GetString() ?? string.Empty;
        if (root.TryGetProperty("country", out var countryElement)) country = countryElement.GetString() ?? string.Empty;
        if (root.TryGetProperty("countryCode", out var codeElement)) code = codeElement.GetString() ?? string.Empty;
    }
    catch
    {
        if (IPAddress.TryParse(body.Trim(), out _)) ip = body.Trim();
    }

    Console.WriteLine($"IP={ip}");
    Console.WriteLine($"CC={code}");
    Console.WriteLine($"COUNTRY={country}");
    Console.WriteLine($"MS={stopwatch.ElapsedMilliseconds}");
    Console.WriteLine("RESULT=OK");
}
catch (Exception ex)
{
    Console.WriteLine($"ERROR={ex.GetType().Name}: {ex.Message}");
    Console.WriteLine("RESULT=FAIL");
    Environment.ExitCode = 2;
}
