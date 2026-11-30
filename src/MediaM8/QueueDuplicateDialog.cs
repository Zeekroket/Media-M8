using System.Windows.Forms;

namespace MediaM8;

internal static class QueueDuplicateDialog
{
    public static bool Confirm(IWin32Window owner, DownloadQueueItem duplicate, string context = "")
    {
        var state = duplicate.State == DownloadQueueState.Downloading
            ? "already downloading"
            : "already waiting in the queue";

        return AppMessageBox.Show(owner,
            $"{context}An equivalent download is {state}.\n\nAdd another copy anyway?",
            "Duplicate download", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }
}
