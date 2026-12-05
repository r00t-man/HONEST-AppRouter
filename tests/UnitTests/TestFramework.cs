namespace Honest.AppRouter.Tests;

/// <summary>Минимальная тестовая обвязка: без внешних зависимостей, детерминированный вывод.</summary>
public enum TestOutcome
{
    Pass,
    Fail,
    Skip
}

public sealed class TestCase
{
    public string Suite { get; init; } = "unit";

    public string Name { get; init; } = string.Empty;

    public Func<Task> Body { get; init; } = () => Task.CompletedTask;
}

public sealed class TestFailure : Exception
{
    public TestFailure(string message) : base(message)
    {
    }
}

public static class Assert
{
    public static void True(bool condition, string message = "ожидалось true")
    {
        if (!condition)
        {
            throw new TestFailure(message);
        }
    }

    public static void False(bool condition, string message = "ожидалось false")
    {
        if (condition)
        {
            throw new TestFailure(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new TestFailure($"ожидалось «{expected}», получено «{actual}»{(message == null ? string.Empty : " · " + message)}");
        }
    }

    public static void NotNull(object? value, string message = "значение null")
    {
        if (value == null)
        {
            throw new TestFailure(message);
        }
    }

    public static void Null(object? value, string message = "ожидалось null")
    {
        if (value != null)
        {
            throw new TestFailure($"{message} · получено «{value}»");
        }
    }

    public static void Contains(string haystack, string needle, string? message = null)
    {
        if (!haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
        {
            throw new TestFailure($"в строке нет «{needle}»{(message == null ? string.Empty : " · " + message)}");
        }
    }

    public static void NotContains(string haystack, string needle, string? message = null)
    {
        if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
        {
            throw new TestFailure($"в строке не должно быть «{needle}»{(message == null ? string.Empty : " · " + message)}");
        }
    }
}

public static class TestHost
{
    private static readonly List<TestCase> Cases = new();

    public static void Add(string suite, string name, Func<Task> body) =>
        Cases.Add(new TestCase { Suite = suite, Name = name, Body = body });

    public static void Add(string suite, string name, Action body) =>
        Cases.Add(new TestCase { Suite = suite, Name = name, Body = () => { body(); return Task.CompletedTask; } });

    public static IReadOnlyList<TestCase> All => Cases;

    public static async Task<int> RunAsync(string filter)
    {
        // Набор "profiles" работает с реальными VPN-профилями и запускается только явно.
        var selected = Cases
            .Where(c => filter == "all"
                ? c.Suite != "profiles"
                : c.Suite.Equals(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var passed = 0;
        var failed = 0;
        var skipped = 0;
        var failures = new List<string>();
        var currentSuite = string.Empty;

        foreach (var test in selected)
        {
            if (test.Suite != currentSuite)
            {
                currentSuite = test.Suite;
                Console.WriteLine();
                Console.WriteLine($"── {currentSuite.ToUpperInvariant()} ────────────────────────────────────────────");
            }

            try
            {
                var task = test.Body();
                var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(300)));

                if (completed != task)
                {
                    throw new TestFailure("таймаут 300 с");
                }

                await task;
                passed++;
                Console.WriteLine($"  PASS  {test.Name}");
            }
            catch (SkipException ex)
            {
                skipped++;
                Console.WriteLine($"  SKIP  {test.Name} — {ex.Message}");
            }
            catch (Exception ex)
            {
                failed++;
                var reason = ex is TestFailure ? ex.Message : ex.GetType().Name + ": " + ex.Message;
                failures.Add($"{test.Name}: {reason}");
                Console.WriteLine($"  FAIL  {test.Name} — {reason}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Итого: PASS {passed} · FAIL {failed} · SKIP {skipped} · всего {selected.Count}");

        if (failures.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Провалы:");
            foreach (var failure in failures)
            {
                Console.WriteLine("  • " + failure);
            }
        }

        return failed == 0 ? 0 : 1;
    }
}

/// <summary>Тест пропущен по объективной причине (нет прав, нет компонента).</summary>
public sealed class SkipException : Exception
{
    public SkipException(string reason) : base(reason)
    {
    }
}
