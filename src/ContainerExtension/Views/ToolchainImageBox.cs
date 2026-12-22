using Avalonia.Automation;
using Avalonia.Controls;

namespace ContainerExtension.Views;

/// <summary>
/// The box of the dashboard's Toolchain Environment section that shows the active toolchain image and switches it
/// to another tag of the same repository.
/// </summary>
internal static class ToolchainImageBox
{
    /// <summary>
    /// Builds the box for <paramref name="activeImage"/> with the given tags of its repository. Every image the user
    /// picks goes to <paramref name="onPicked"/>, also one that was active before.
    /// </summary>
    internal static ComboBox Create(string activeImage, IReadOnlyList<string> tags, Action<string> onPicked)
    {
        var comboBox = new ComboBox();
        AutomationProperties.SetName(comboBox, "Active toolchain image and tag");
        var repository = RepositoryOf(activeImage);
        var items = tags.Select(t => $"{repository}:{t}").ToList();
        // The registry returns its newest tags only, so the active image can be missing from them.
        if (!items.Contains(activeImage, StringComparer.Ordinal))
        {
            items.Insert(0, activeImage);
        }
        comboBox.ItemsSource = items;
        comboBox.SelectedItem = activeImage;

        comboBox.SelectionChanged += (s, e) =>
        {
            if (comboBox.SelectedItem is string newImage)
            {
                onPicked(newImage);
            }
        };
        return comboBox;
    }

    // The image without its digest and its tag; a colon before the last slash belongs to the port of the registry.
    private static string RepositoryOf(string image)
    {
        var at = image.IndexOf('@', StringComparison.Ordinal);
        var name = at < 0 ? image : image[..at];
        var colon = name.IndexOf(':', name.LastIndexOf('/') + 1);
        return colon < 0 ? name : name[..colon];
    }
}
