namespace Honest.AppRouter.Cli;

internal static class TuiNavigation
{
    public static int Move(int current, int delta, int count)
    {
        if (count <= 0)
        {
            return 0;
        }

        return Math.Clamp(current + delta, 0, count - 1);
    }

    public static int WindowStart(int selected, int count, int visibleRows)
    {
        if (count <= 0 || visibleRows <= 0)
        {
            return 0;
        }

        var safeSelected = Math.Clamp(selected, 0, count - 1);
        return Math.Clamp(safeSelected - visibleRows / 2, 0, Math.Max(0, count - visibleRows));
    }
}
