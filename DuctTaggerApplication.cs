using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

public class DuctTaggerApplication : IExternalApplication
{
    private const string TabName = "Teplov";
    private const string PanelName = "DuctTagger";
    private const string ButtonInternalName = "DuctTagger.PlaceTags";
    private const string ButtonText = "Duct\nTagger";

    public Result OnStartup(UIControlledApplication application)
    {
        try
        {
            EnsureRibbonTab(application, TabName);

            RibbonPanel panel = application
                .GetRibbonPanels(TabName)
                .FirstOrDefault(x => string.Equals(x.Name, PanelName, StringComparison.Ordinal))
                ?? application.CreateRibbonPanel(TabName, PanelName);

            string assemblyPath = Assembly.GetExecutingAssembly().Location;

            if (panel.GetItems().OfType<PushButton>().Any(x => x.Name == ButtonInternalName))
            {
                return Result.Succeeded;
            }

            PushButtonData buttonData = new PushButtonData(
                ButtonInternalName,
                ButtonText,
                assemblyPath,
                typeof(PlaceDuctTagsByDirectionCommand).FullName);

            ApplyIcons(buttonData, Path.GetDirectoryName(assemblyPath));

            PushButton? button = panel.AddItem(buttonData) as PushButton;
            string? assemblyDirectory = Path.GetDirectoryName(assemblyPath);

            if (button != null)
            {
                button.ToolTip = "Размещает марки воздуховодов и воздухораспределителей с предварительным просмотром.";
                ApplyIcons(button, assemblyDirectory);
            }

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            TaskDialog.Show("DuctTagger", $"Не удалось создать ribbon-кнопку.\n\n{ex.Message}");
            return Result.Failed;
        }
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        return Result.Succeeded;
    }

    private static void EnsureRibbonTab(UIControlledApplication application, string tabName)
    {
        try
        {
            application.CreateRibbonTab(tabName);
        }
        catch
        {
        }
    }

    private static void ApplyIcons(PushButton button, string? assemblyDirectory)
    {
        if (button == null || string.IsNullOrWhiteSpace(assemblyDirectory))
        {
            return;
        }

        string assetsDirectory = Path.Combine(assemblyDirectory, "Assets");
        string largeIconPath = Path.Combine(assetsDirectory, "DuctTaggerIcon-32.png");
        string smallIconPath = Path.Combine(assetsDirectory, "DuctTaggerIcon-16.png");

        if (File.Exists(largeIconPath))
        {
            button.LargeImage = LoadBitmap(largeIconPath);
        }

        if (File.Exists(smallIconPath))
        {
            button.Image = LoadBitmap(smallIconPath);
        }
    }

    private static void ApplyIcons(ButtonData buttonData, string? assemblyDirectory)
    {
        if (buttonData == null || string.IsNullOrWhiteSpace(assemblyDirectory))
        {
            return;
        }

        string assetsDirectory = Path.Combine(assemblyDirectory, "Assets");
        string largeIconPath = Path.Combine(assetsDirectory, "DuctTaggerIcon-32.png");
        string smallIconPath = Path.Combine(assetsDirectory, "DuctTaggerIcon-16.png");

        if (File.Exists(largeIconPath))
        {
            buttonData.LargeImage = LoadBitmap(largeIconPath);
        }

        if (File.Exists(smallIconPath))
        {
            buttonData.Image = LoadBitmap(smallIconPath);
        }
    }

    private static BitmapImage LoadBitmap(string path)
    {
        BitmapImage image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
