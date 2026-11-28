namespace MediaM8;

internal static class ExitConfirmation
{
    public static string? GetMessage(bool active, int pending, bool queueSaved = true)
    {
        if (!active && pending == 0 && queueSaved)
            return null;

        var lines = new List<string>();
        if (active)
            lines.Add("The active download or playlist preparation will be stopped.");
        if (pending > 0)
            lines.Add(pending == 1
                ? (queueSaved ? "The waiting download will be kept and restored paused." : "The waiting download may be lost.")
                : (queueSaved ? $"All {pending} waiting downloads will be kept and restored paused." : $"All {pending} waiting downloads may be lost."));
        if (!queueSaved)
            lines.Add("Queue changes could not be saved. The previous saved queue may reappear on restart.");

        return string.Join(Environment.NewLine, lines) +
            Environment.NewLine + Environment.NewLine + "Close Media M8?";
    }
}
