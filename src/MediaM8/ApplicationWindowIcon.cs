using System.Drawing;
using System.Windows.Forms;

namespace MediaM8;

internal static class ApplicationWindowIcon
{
    // One shared icon stays alive for the lifetime of the process. Forms may
    // be opened and disposed independently without owning this icon.
    private static readonly Lazy<Icon?> SharedIcon = new(Load);

    public static void Apply(Form form)
    {
        if (!form.ShowIcon)
            return;

        try
        {
            if (SharedIcon.Value is { } icon)
                form.Icon = icon;
        }
        catch
        {
            // An icon failure must not prevent a window from opening.
        }
    }

    private static Icon? Load()
    {
        try
        {
            return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            return null;
        }
    }
}
