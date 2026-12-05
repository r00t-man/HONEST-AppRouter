using Honest.AppRouter.Tests;

Console.OutputEncoding = System.Text.Encoding.UTF8;

var filter = args.Length > 0 ? args[0].ToLowerInvariant() : "all";

Console.WriteLine();
Console.WriteLine("══ HONEST AppRouter · тестовый набор ═══════════════════════════════");
Console.WriteLine($"   ОС: {Environment.OSVersion.VersionString}, x64: {Environment.Is64BitOperatingSystem}");
Console.WriteLine($"   .NET: {Environment.Version}");
Console.WriteLine($"   Набор: {filter}");
Console.WriteLine($"   xray: {RuntimeTests.FindXray() ?? "не найден"}");

ParserTests.Register();
GeneratorTests.Register();
RuntimeTests.Register();
RealProfileTests.Register();
AmneziaWgTests.Register();
AwgCompatibilityTests.Register();
JsonSubscriptionTests.Register();
TuiNavigationTests.Register();

var exitCode = await TestHost.RunAsync(filter);
Console.WriteLine();
return exitCode;
