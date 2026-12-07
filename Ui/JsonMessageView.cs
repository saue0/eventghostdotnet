using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Control = System.Windows.Controls.Control;
using FontFamily = System.Windows.Media.FontFamily;
using TreeView = System.Windows.Controls.TreeView;

namespace EventGhostDotNet.Ui;

internal static class JsonMessageView
{
    private static readonly JsonSerializerOptions PropertyNameOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static TreeView? TryCreate(string message)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(message);
            if (document.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                return null;
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }

        var tree = new TreeView
        {
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Consolas")
        };
        tree.Background = System.Windows.Media.Brushes.Transparent;
        tree.SetResourceReference(Control.ForegroundProperty, "PrimaryTextBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(tree, ScrollBarVisibility.Auto);

        var item = CreateItem(root, null);
        tree.Items.Add(item);
        item.IsExpanded = true;
        return tree;
    }

    private static TreeViewItem CreateItem(JsonElement value, string? name)
    {
        var isObject = value.ValueKind == JsonValueKind.Object;
        var isArray = value.ValueKind == JsonValueKind.Array;
        var hasChildren = isObject ? value.EnumerateObject().MoveNext()
            : isArray && value.GetArrayLength() > 0;
        var displayValue = isObject ? hasChildren ? "{ ... }" : "{}"
            : isArray ? hasChildren ? "[ ... ]" : "[]"
            : value.GetRawText();
        var item = new TreeViewItem { Header = name is null ? displayValue : $"{name} : {displayValue}" };

        if (hasChildren)
        {
            var loaded = false;
            item.Items.Add(new TreeViewItem());
            item.Expanded += (_, args) =>
            {
                if (!ReferenceEquals(args.OriginalSource, item) || loaded)
                    return;
                loaded = true;
                item.Items.Clear();
                if (isObject)
                {
                    foreach (var property in value.EnumerateObject())
                        item.Items.Add(CreateItem(property.Value, JsonSerializer.Serialize(property.Name, PropertyNameOptions)));
                }
                else
                {
                    var index = 0;
                    foreach (var element in value.EnumerateArray())
                        item.Items.Add(CreateItem(element, $"[{index++}]"));
                }
            };
        }

        return item;
    }
}
