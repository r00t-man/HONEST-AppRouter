using Honest.AppRouter.Cli;

namespace Honest.AppRouter.Tests;

public static class TuiNavigationTests
{
    public static void Register()
    {
        TestHost.Add("tui", "Выбор строки ограничен длиной списка", SelectionIsClamped);
        TestHost.Add("tui", "Окно списка следует за выбранной строкой", WindowFollowsSelection);
    }

    private static Task SelectionIsClamped()
    {
        Assert.Equal(0, TuiNavigation.Move(0, -1, 3));
        Assert.Equal(2, TuiNavigation.Move(2, 1, 3));
        Assert.Equal(0, TuiNavigation.Move(7, 1, 0));
        return Task.CompletedTask;
    }

    private static Task WindowFollowsSelection()
    {
        Assert.Equal(0, TuiNavigation.WindowStart(0, 15, 7));
        Assert.Equal(5, TuiNavigation.WindowStart(8, 15, 7));
        Assert.Equal(8, TuiNavigation.WindowStart(14, 15, 7));
        return Task.CompletedTask;
    }
}
