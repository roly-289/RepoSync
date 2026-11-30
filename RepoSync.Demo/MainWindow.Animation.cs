using System.Windows.Media;
using UIKit.Controls;

namespace RepoSync;

public partial class MainWindow
{
    // The cell flash and the typewriter text swap are GridAnimations in UIKit.Controls.
    void Flash(RepoItem item, string header, Color color, Color settle) => GridAnimations.FlashCell(Grid, item, header, color, settle);

    static Task TypeSwap(string old, string @new, Action<string> set) => GridAnimations.TypeSwap(old, @new, set);
}
