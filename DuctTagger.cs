using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

using WpfButton = System.Windows.Controls.Button;
using WpfBorder = System.Windows.Controls.Border;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfGrid = System.Windows.Controls.Grid;
using WpfRowDefinition = System.Windows.Controls.RowDefinition;
using WpfSlider = System.Windows.Controls.Slider;
using WpfStackPanel = System.Windows.Controls.StackPanel;
using WpfTextBlock = System.Windows.Controls.TextBlock;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfWrapPanel = System.Windows.Controls.WrapPanel;

[Transaction(TransactionMode.Manual)]
public class PlaceDuctTagsByDirectionCommand : IExternalCommand
{
    private static IList<Reference> GetSelectedOrPickMepReferences(
        UIDocument uiDoc,
        Document doc)
    {
        ICollection<ElementId> selectedIds = uiDoc.Selection.GetElementIds();

        List<Reference> refs = selectedIds
            .Select(id => doc.GetElement(id))
            .Where(IsSupportedElement)
            .Select(e => new Reference(e))
            .ToList();

        if (refs.Count > 0)
        {
            return refs;
        }

        return uiDoc.Selection.PickObjects(
            ObjectType.Element,
            new MepTaggableSelectionFilter(),
            "Выберите воздуховоды и/или воздухораспределители");
    }

    private static bool IsSupportedElement(Element element)
    {
        if (element?.Category == null)
        {
            return false;
        }

        int categoryId = element.Category.Id.IntegerValue;

        return categoryId == (int)BuiltInCategory.OST_DuctCurves
            || categoryId == (int)BuiltInCategory.OST_DuctTerminal;
    }

    private static bool IsDuct(Element element)
    {
        return element?.Category?.Id.IntegerValue == (int)BuiltInCategory.OST_DuctCurves;
    }

    private static bool IsDuctTerminal(Element element)
    {
        return element?.Category?.Id.IntegerValue == (int)BuiltInCategory.OST_DuctTerminal;
    }

    public Result Execute(
        ExternalCommandData commandData,
        ref string message,
        ElementSet elements)
    {
        UIDocument uiDoc = commandData.Application.ActiveUIDocument;
        Document doc = uiDoc.Document;
        View view = doc.ActiveView;

        if (view == null)
        {
            message = "Нет активного вида.";
            return Result.Failed;
        }

        View3D view3D = view as View3D;
        if (view3D != null)
        {
            if (view3D.IsPerspective)
            {
                message = "Perspective 3D не поддерживается для марок.";
                return Result.Failed;
            }

            if (!view3D.IsLocked)
            {
                message = "3D вид должен быть заблокирован.";
                return Result.Failed;
            }
        }

        IList<Reference> pickedRefs;

        try
        {
            pickedRefs = GetSelectedOrPickMepReferences(uiDoc, doc);

            if (pickedRefs == null || pickedRefs.Count == 0)
            {
                return Result.Cancelled;
            }
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            return Result.Cancelled;
        }

        List<TagPlacementData> placements = pickedRefs
            .Select(r =>
            {
                Element element = doc.GetElement(r);
                XYZ center = GetElementPoint(element, view);

                return new TagPlacementData(r, element, center, 0.0);
            })
            .Where(x => x.Element != null && x.Center != null)
            .ToList();

        if (placements.Count == 0)
        {
            message = "Не удалось получить точки элементов.";
            return Result.Failed;
        }

        TaggerSettings settings = TaggerSettings.Load();

        bool hasDucts = placements.Any(x => IsDuct(x.Element));
        bool hasAirTerminals = placements.Any(x => IsDuctTerminal(x.Element));

        List<FamilySymbol> ductTagTypes = null;
        List<FamilySymbol> terminalTagTypes = null;

        if (hasDucts)
        {
            ductTagTypes = GetTagTypesByCategory(
                doc,
                BuiltInCategory.OST_DuctTags);

            if (ductTagTypes.Count == 0)
            {
                message = "Нет типов марок воздуховодов.";
                return Result.Failed;
            }
        }

        if (hasAirTerminals)
        {
            terminalTagTypes = GetTagTypesByCategory(
                doc,
                BuiltInCategory.OST_DuctTerminalTags);

            if (terminalTagTypes.Count == 0)
            {
                message = "Нет типов марок воздухораспределителей.";
                return Result.Failed;
            }
        }

        XYZ viewNormal = view.ViewDirection.Normalize();
        XYZ localY = view.RightDirection.Normalize();
        XYZ localX = localY.CrossProduct(viewNormal).Normalize();

        double mainLength = UnitUtils.ConvertToInternalUnits(
            Math.Max(300.0, settings.MainLengthMm),
            UnitTypeId.Millimeters);

        double shelfLength = ShelfLengthConversion.MmFromVisibleShelfLengthMm(
            Math.Max(100.0, settings.ShelfLengthMm));

        TagPlacementData templatePlacement = placements[0];

        XYZ templateLeaderEndPoint = GetElementPoint(
            templatePlacement.Element,
            view);

        if (templateLeaderEndPoint == null)
        {
            message = "Не удалось получить точку привязки первого элемента.";
            return Result.Failed;
        }

        XYZ templateElbowPoint = templateLeaderEndPoint;
        XYZ templateHeadPoint = templateElbowPoint + localY.Multiply(shelfLength);

        placements = placements
            .Select(x =>
            {
                double projection = (x.Center - templateLeaderEndPoint).DotProduct(localX);
                return new TagPlacementData(x.Reference, x.Element, x.Center, projection);
            })
            .OrderBy(x => x.Projection)
            .ToList();

        TagPreviewHandler handler = new TagPreviewHandler();
        ExternalEvent externalEvent = ExternalEvent.Create(handler);

        TagPreviewLauncher launcher = new TagPreviewLauncher(
            uiDoc,
            doc,
            view,
            placements,
            settings,
            ductTagTypes,
            terminalTagTypes,
            localX,
            localY,
            mainLength,
            shelfLength,
            templateLeaderEndPoint,
            templateElbowPoint,
            templateHeadPoint,
            handler,
            externalEvent);

        launcher.Start();

        return Result.Succeeded;
    }

    private sealed class TagPreviewLauncher
    {
        private readonly UIDocument _uiDoc;
        private readonly Document _doc;
        private readonly View _view;
        private readonly List<TagPlacementData> _placements;
        private readonly TaggerSettings _settings;
        private readonly List<FamilySymbol> _ductTagTypes;
        private readonly List<FamilySymbol> _terminalTagTypes;
        private readonly XYZ _localX;
        private readonly XYZ _localY;
        private readonly double _mainLength;
        private readonly double _shelfLength;
        private readonly XYZ _templateLeaderEndPoint;
        private readonly XYZ _templateElbowPoint;
        private readonly XYZ _templateHeadPoint;
        private readonly TagPreviewHandler _handler;
        private readonly ExternalEvent _externalEvent;

        private FamilySymbol _selectedDuctTagType;
        private FamilySymbol _selectedAirTerminalTagType;

        public TagPreviewLauncher(
            UIDocument uiDoc,
            Document doc,
            View view,
            List<TagPlacementData> placements,
            TaggerSettings settings,
            List<FamilySymbol> ductTagTypes,
            List<FamilySymbol> terminalTagTypes,
            XYZ localX,
            XYZ localY,
            double mainLength,
            double shelfLength,
            XYZ templateLeaderEndPoint,
            XYZ templateElbowPoint,
            XYZ templateHeadPoint,
            TagPreviewHandler handler,
            ExternalEvent externalEvent)
        {
            _uiDoc = uiDoc;
            _doc = doc;
            _view = view;
            _placements = placements;
            _settings = settings;
            _ductTagTypes = ductTagTypes;
            _terminalTagTypes = terminalTagTypes;
            _localX = localX;
            _localY = localY;
            _mainLength = mainLength;
            _shelfLength = shelfLength;
            _templateLeaderEndPoint = templateLeaderEndPoint;
            _templateElbowPoint = templateElbowPoint;
            _templateHeadPoint = templateHeadPoint;
            _handler = handler;
            _externalEvent = externalEvent;
        }

        public void Start()
        {
            if (_ductTagTypes != null)
            {
                TagTypePickerWindow.ShowPicker(
                    _ductTagTypes,
                    "Выбор типа марки воздуховода",
                    _settings.DuctTagName,
                    _settings,
                    selectedSymbol =>
                    {
                        if (selectedSymbol == null)
                        {
                            return;
                        }

                        _selectedDuctTagType = selectedSymbol;
                        ContinueAfterDuctSelection();
                    });

                return;
            }

            ContinueAfterDuctSelection();
        }

        private void ContinueAfterDuctSelection()
        {
            if (_terminalTagTypes != null)
            {
                TagTypePickerWindow.ShowPicker(
                    _terminalTagTypes,
                    "Выбор типа марки воздухораспределителя",
                    _settings.TerminalTagName,
                    _settings,
                    selectedSymbol =>
                    {
                        if (selectedSymbol == null)
                        {
                            return;
                        }

                        _selectedAirTerminalTagType = selectedSymbol;
                        OpenPreview();
                    });

                return;
            }

            OpenPreview();
        }

        private void OpenPreview()
        {
            TagPreviewContext context = new TagPreviewContext
            {
                UiDoc = _uiDoc,
                Doc = _doc,
                View = _view,

                SelectedDuctTagType = _selectedDuctTagType,
                SelectedAirTerminalTagType = _selectedAirTerminalTagType,

                Placements = _placements,

                TemplateLeaderEndPoint = _templateLeaderEndPoint,
                TemplateElbowPoint = _templateElbowPoint,
                TemplateHeadPoint = _templateHeadPoint,

                LocalX = _localX,
                LocalY = _localY,

                MainLength = _mainLength,
                ShelfLength = _shelfLength,
                AngleDegrees = _settings.AngleDegrees,
                FlipY = _settings.FlipY,

                Settings = _settings
            };

            _handler.Context = context;
            _handler.RequestType = PreviewRequestType.UpdatePreview;

            TagPreviewWindow window = new TagPreviewWindow(
                context,
                _handler,
                _externalEvent);

            window.Show();

            _handler.RequestType = PreviewRequestType.UpdatePreview;
            _externalEvent.Raise();
        }
    }

    private static List<FamilySymbol> GetTagTypesByCategory(
        Document doc,
        BuiltInCategory builtInCategory)
    {
        return new FilteredElementCollector(doc)
            .OfClass(typeof(FamilySymbol))
            .Cast<FamilySymbol>()
            .Where(x =>
                x.Category != null &&
                x.Category.Id.IntegerValue == (int)builtInCategory)
            .OrderBy(x => x.FamilyName)
            .ThenBy(x => x.Name)
            .ToList();
    }

    public static XYZ GetElementPoint(
        Element element,
        View view)
    {
        if (element == null)
        {
            return null;
        }

        if (IsDuctTerminal(element))
        {
            LocationPoint terminalPoint = element.Location as LocationPoint;
            if (terminalPoint != null)
            {
                return terminalPoint.Point;
            }
        }

        LocationCurve locationCurve = element.Location as LocationCurve;
        if (locationCurve?.Curve != null)
        {
            Curve curve = locationCurve.Curve;
            return (curve.GetEndPoint(0) + curve.GetEndPoint(1)) * 0.5;
        }

        LocationPoint locationPoint = element.Location as LocationPoint;
        if (locationPoint != null)
        {
            return locationPoint.Point;
        }

        BoundingBoxXYZ bb = element.get_BoundingBox(view);
        if (bb == null)
        {
            bb = element.get_BoundingBox(null);
        }

        if (bb != null)
        {
            return (bb.Min + bb.Max) * 0.5;
        }

        return null;
    }

    public static XYZ GetLeaderAttachPoint(
        Element element,
        XYZ headPoint,
        View view)
    {
        return GetElementPoint(element, view);
    }
}

public enum PreviewRequestType
{
    UpdatePreview,
    ApplyTags,
    ClosePreview
}

public class TagPreviewContext
{
    public UIDocument UiDoc
    {
        get;
        set;
    }

    public Document Doc
    {
        get;
        set;
    }

    public View View
    {
        get;
        set;
    }

    public FamilySymbol SelectedDuctTagType
    {
        get;
        set;
    }

    public FamilySymbol SelectedAirTerminalTagType
    {
        get;
        set;
    }

    public List<TagPlacementData> Placements
    {
        get;
        set;
    }

    public XYZ TemplateLeaderEndPoint
    {
        get;
        set;
    }

    public XYZ TemplateElbowPoint
    {
        get;
        set;
    }

    public XYZ TemplateHeadPoint
    {
        get;
        set;
    }

    public XYZ LocalX
    {
        get;
        set;
    }

    public XYZ LocalY
    {
        get;
        set;
    }

    public double MainLength
    {
        get;
        set;
    }

    public double ShelfLength
    {
        get;
        set;
    }

    public double AngleDegrees
    {
        get;
        set;
    }

    public bool FlipY
    {
        get;
        set;
    }

    public double ShelfLengthMm
    {
        get;
        set;
    }

    public TaggerSettings Settings
    {
        get;
        set;
    }
}

public class TagPreviewHandler : IExternalEventHandler
{
    public PreviewRequestType RequestType
    {
        get;
        set;
    }

    public TagPreviewContext Context
    {
        get;
        set;
    }

    public void Execute(UIApplication app)
    {
        if (Context == null)
        {
            return;
        }

        switch (RequestType)
        {
            case PreviewRequestType.UpdatePreview:
                PreviewDrawer.Update(Context);
                break;

            case PreviewRequestType.ApplyTags:
                PreviewDrawer.Apply(Context);
                break;

            case PreviewRequestType.ClosePreview:
                PreviewDrawer.Clear(Context);
                break;
        }
    }

    public string GetName()
    {
        return "Tag preview handler";
    }
}

public class TagPreviewWindow : Window
{
    private readonly TagPreviewContext _context;
    private readonly TagPreviewHandler _handler;
    private readonly ExternalEvent _externalEvent;
    private readonly WpfTextBlock _status;
    private bool _applied;

    public TagPreviewWindow(
        TagPreviewContext context,
        TagPreviewHandler handler,
        ExternalEvent externalEvent)
    {
        _context = context;
        _handler = handler;
        _externalEvent = externalEvent;

        Title = "Набор марок";
        Width = 400;
        Height = 320;
        ApplySavedPosition(
            _context.Settings?.PreviewWindowLeft,
            _context.Settings?.PreviewWindowTop);
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        Background = System.Windows.Media.Brushes.Transparent;

        WpfBorder mainBorder = new WpfBorder
        {
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.White),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(200, 200, 200)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12)
        };

        WpfGrid grid = new WpfGrid();

        for (int i = 0; i < 7; i++)
        {
            grid.RowDefinitions.Add(new WpfRowDefinition());
        }

        WpfTextBlock shoulderLabel = new WpfTextBlock
        {
            Text = "Плечо, мм",
            Margin = new Thickness(0, 0, 0, 4)
        };
        WpfGrid.SetRow(shoulderLabel, 0);
        grid.Children.Add(shoulderLabel);

        WpfSlider shoulderSlider = new WpfSlider
        {
            Minimum = 300,
            Maximum = 3000,
            Value = Math.Max(300, ToMm(_context.MainLength)),
            TickFrequency = 5,
            IsSnapToTickEnabled = true
        };
        shoulderSlider.ValueChanged += (s, e) =>
        {
            _context.MainLength = Mm(shoulderSlider.Value);
            RaiseUpdate();
        };
        WpfGrid.SetRow(shoulderSlider, 1);
        grid.Children.Add(shoulderSlider);

        WpfTextBlock angleLabel = new WpfTextBlock
        {
            Text = "Угол, °",
            Margin = new Thickness(0, 8, 0, 4)
        };
        WpfGrid.SetRow(angleLabel, 2);
        grid.Children.Add(angleLabel);

        WpfSlider angleSlider = new WpfSlider
        {
            Minimum = -180,
            Maximum = 180,
            Value = _context.AngleDegrees,
            TickFrequency = 5,
            IsSnapToTickEnabled = true
        };
        angleSlider.ValueChanged += (s, e) =>
        {
            _context.AngleDegrees = angleSlider.Value;
            RaiseUpdate();
        };
        WpfGrid.SetRow(angleSlider, 3);
        grid.Children.Add(angleSlider);

        WpfTextBlock shelfLabel = new WpfTextBlock
        {
            Text = "Полка, мм",
            Margin = new Thickness(0, 8, 0, 4)
        };
        WpfGrid.SetRow(shelfLabel, 4);
        grid.Children.Add(shelfLabel);

        WpfTextBox shelfTextBox = new WpfTextBox
        {
            Text = Math.Max(100, ShelfLengthConversion.ToVisibleShelfLengthMm(_context.ShelfLength)).ToString("F0"),
            Width = 120,
            Padding = new Thickness(6, 4, 6, 4)
        };
        shelfTextBox.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(4));
        shelfTextBox.LostFocus += (s, e) =>
        {
            ApplyShelfLengthInput(shelfTextBox);
        };
        shelfTextBox.KeyDown += (s, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter)
            {
                return;
            }

            ApplyShelfLengthInput(shelfTextBox);
        };
        WpfGrid.SetRow(shelfTextBox, 5);
        grid.Children.Add(shelfTextBox);

        WpfWrapPanel optionsPanel = new WpfWrapPanel
        {
            Margin = new Thickness(0, 8, 0, 8)
        };

        WpfCheckBox flip = new WpfCheckBox
        {
            Content = "Flip",
            VerticalAlignment = VerticalAlignment.Center
        };
        flip.IsChecked = _context.FlipY;
        flip.Checked += (s, e) =>
        {
            _context.FlipY = true;
            RaiseUpdate();
        };
        flip.Unchecked += (s, e) =>
        {
            _context.FlipY = false;
            RaiseUpdate();
        };
        optionsPanel.Children.Add(flip);

        WpfGrid.SetRow(optionsPanel, 6);
        grid.Children.Add(optionsPanel);

        _status = new WpfTextBlock
        {
            Margin = new Thickness(0, 8, 0, 8)
        };
        UpdateStatus();

        WpfWrapPanel actionPanel = new WpfWrapPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };

        WpfButton apply = CreateButton("Применить");
        apply.Click += (s, e) =>
        {
            _applied = true;
            _handler.RequestType = PreviewRequestType.ApplyTags;
            _externalEvent.Raise();
            Close();
        };

        WpfButton cancel = CreateButton("Отмена");
        cancel.Click += (s, e) =>
        {
            _handler.RequestType = PreviewRequestType.ClosePreview;
            _externalEvent.Raise();
            Close();
        };

        actionPanel.Children.Add(apply);
        actionPanel.Children.Add(cancel);

        WpfTextBlock titleText = new WpfTextBlock
        {
            Text = "Набор марок",
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 8)
        };

        WpfButton closeButton = new WpfButton
        {
            Content = "✕",
            Width = 28,
            Height = 28,
            FontWeight = FontWeights.Bold,
            Padding = new Thickness(0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = System.Windows.VerticalAlignment.Top
        };
        closeButton.Click += (s, e) =>
        {
            _handler.RequestType = PreviewRequestType.ClosePreview;
            _externalEvent.Raise();
            Close();
        };

        WpfGrid titleGrid = new WpfGrid();
        titleGrid.Children.Add(titleText);
        titleGrid.Children.Add(closeButton);
        titleGrid.MouseLeftButtonDown += OnTitleBarMouseLeftButtonDown;
        titleText.MouseLeftButtonDown += OnTitleBarMouseLeftButtonDown;

        WpfStackPanel contentPanel = new WpfStackPanel();
        contentPanel.Children.Add(titleGrid);
        contentPanel.Children.Add(grid);
        contentPanel.Children.Add(_status);
        contentPanel.Children.Add(actionPanel);

        mainBorder.Child = contentPanel;
        Content = mainBorder;

        Closed += OnClosed;
    }

    private void OnClosed(object sender, EventArgs e)
    {
        SaveWindowPosition();

        if (_applied)
        {
            return;
        }

        _handler.RequestType = PreviewRequestType.ClosePreview;
        _externalEvent.Raise();
    }

    private void SaveWindowPosition()
    {
        TaggerSettings settings = _context.Settings;
        if (settings == null)
        {
            return;
        }

        settings.PreviewWindowLeft = Left;
        settings.PreviewWindowTop = Top;
        settings.Save();
    }

    private void ApplySavedPosition(double? left, double? top)
    {
        if (left is not double savedLeft || top is not double savedTop)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        if (double.IsNaN(savedLeft)
            || double.IsInfinity(savedLeft)
            || double.IsNaN(savedTop)
            || double.IsInfinity(savedTop))
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = savedLeft;
        Top = savedTop;
    }

    private void OnTitleBarMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch
        {
        }
    }

    private void RaiseUpdate()
    {
        UpdateStatus();
        _handler.RequestType = PreviewRequestType.UpdatePreview;
        _externalEvent.Raise();
    }

    private void UpdateStatus()
    {
        _status.Text =
            $"Плечо: {ToMm(_context.MainLength):F0} мм   " +
            $"Угол: {_context.AngleDegrees:F0}°   " +
            $"Полка: {ShelfLengthConversion.ToVisibleShelfLengthMm(_context.ShelfLength):F0} мм";
    }

    private void ApplyShelfLengthInput(WpfTextBox textBox)
    {
        if (textBox == null)
        {
            return;
        }

        if (!double.TryParse(textBox.Text, out double shelfLengthMm))
        {
            textBox.Text = ShelfLengthConversion.ToVisibleShelfLengthMm(_context.ShelfLength).ToString("F0");
            return;
        }

        shelfLengthMm = Math.Max(100.0, shelfLengthMm);
        _context.ShelfLength = ShelfLengthConversion.MmFromVisibleShelfLengthMm(shelfLengthMm);
        textBox.Text = shelfLengthMm.ToString("F0");
        RaiseUpdate();
    }

    private static WpfButton CreateButton(string text)
    {
        var button = new WpfButton
        {
            Content = text,
            Width = 100,
            Margin = new Thickness(8, 4, 8, 4),
            Padding = new Thickness(8, 4, 8, 4)
        };
        ButtonStyleHelper.ApplyRoundedStyle(button);
        return button;
    }

    private static double Mm(double value)
    {
        return UnitUtils.ConvertToInternalUnits(value, UnitTypeId.Millimeters);
    }

    private static double ToMm(double value)
    {
        return UnitUtils.ConvertFromInternalUnits(value, UnitTypeId.Millimeters);
    }
}

public static class ShelfLengthConversion
{
    public static double MmFromVisibleShelfLengthMm(double visibleShelfLengthMm)
    {
        return UnitUtils.ConvertToInternalUnits(
            visibleShelfLengthMm * 2.0 / 3.0,
            UnitTypeId.Millimeters);
    }

    public static double ToVisibleShelfLengthMm(double internalShelfLength)
    {
        return UnitUtils.ConvertFromInternalUnits(
            internalShelfLength,
            UnitTypeId.Millimeters) * 3.0 / 2.0;
    }
}

public class PreviewDrawer
{
    private static readonly List<ElementId> PreviewIds = new List<ElementId>();
    private static readonly double DefaultHeadOffset =
        UnitUtils.ConvertToInternalUnits(10.0, UnitTypeId.Millimeters);

    public static void Update(TagPreviewContext context)
    {
        Clear(context);

        Document doc = context.Doc;
        View view = context.View;

        using (Transaction tx = new Transaction(doc, "Update tag preview"))
        {
            tx.Start();

            foreach (TagPlacementData placement in context.Placements)
            {
                XYZ leaderEndPoint = PlaceDuctTagsByDirectionCommand.GetElementPoint(
                    placement.Element,
                    view);

                if (leaderEndPoint == null)
                {
                    continue;
                }

                GetTransformedPoints(
                    context,
                    leaderEndPoint,
                    out XYZ elbowPoint,
                    out XYZ headPoint,
                    out XYZ radialDir,
                    out XYZ shelfDir);

                List<ElementId> createdIds = new List<ElementId>();

                XYZ actualShelfDir = headPoint - elbowPoint;
                if (actualShelfDir.GetLength() < 1e-9)
                {
                    actualShelfDir = shelfDir;
                }

                actualShelfDir = actualShelfDir.Normalize();

                double previewShelfLength = context.ShelfLength * 1.5;
                double previewAnchorOffset = context.ShelfLength * 0.5;
                double halfWidth = context.FlipY
                    ? previewAnchorOffset
                    : 0.0;

                XYZ finalElbowPoint = elbowPoint - actualShelfDir.Multiply(halfWidth);

                XYZ previewShelfStart = elbowPoint;
                XYZ previewShelfEnd = elbowPoint + actualShelfDir.Multiply(previewShelfLength);

                if (context.FlipY)
                {
                    previewShelfStart = elbowPoint;
                    previewShelfEnd = elbowPoint + actualShelfDir.Multiply(previewShelfLength);
                }

                if (context.FlipY)
                {
                    XYZ previewShelfShift = actualShelfDir.Multiply(-context.ShelfLength * 0.5);
                    previewShelfStart += previewShelfShift;
                    previewShelfEnd += previewShelfShift;
                }

                Element shoulder = CreatePreviewCurve(doc, view, leaderEndPoint, finalElbowPoint);
                if (shoulder != null)
                {
                    createdIds.Add(shoulder.Id);
                }

                Element shelf = CreatePreviewCurve(doc, view, previewShelfStart, previewShelfEnd);
                if (shelf != null)
                {
                    createdIds.Add(shelf.Id);
                }

                ApplyPreviewOverrides(view, createdIds);
                PreviewIds.AddRange(createdIds);
            }

            tx.Commit();
        }
    }

    public static void Apply(TagPreviewContext context)
    {
        try
        {
            Clear(context);

            Document doc = context.Doc;
            View view = context.View;

            using (Transaction tx = new Transaction(doc, "Place duct and terminal tags"))
            {
                tx.Start();

                if (context.SelectedDuctTagType != null && !context.SelectedDuctTagType.IsActive)
                {
                    context.SelectedDuctTagType.Activate();
                }

                if (context.SelectedAirTerminalTagType != null && !context.SelectedAirTerminalTagType.IsActive)
                {
                    context.SelectedAirTerminalTagType.Activate();
                }

                doc.Regenerate();

                foreach (TagPlacementData placement in context.Placements)
                {
                    FamilySymbol tagType = GetTagTypeForElement(
                        placement.Element,
                        context.SelectedDuctTagType,
                        context.SelectedAirTerminalTagType);

                    if (tagType == null)
                    {
                        continue;
                    }

                    XYZ leaderEndPoint = PlaceDuctTagsByDirectionCommand.GetElementPoint(
                        placement.Element,
                        view);

                    if (leaderEndPoint == null)
                    {
                        continue;
                    }

                    GetTransformedPoints(
                        context,
                        leaderEndPoint,
                        out XYZ elbowPoint,
                        out XYZ headPoint,
                        out XYZ radialDir,
                        out XYZ shelfDir);

                    IndependentTag tag = IndependentTag.Create(
                        doc,
                        view.Id,
                        placement.Reference,
                        true,
                        TagMode.TM_ADDBY_CATEGORY,
                        TagOrientation.Horizontal,
                        headPoint);

                    if (tag == null)
                    {
                        continue;
                    }

                    if (tag.GetTypeId() != tagType.Id)
                    {
                        tag.ChangeTypeId(tagType.Id);
                    }

                    tag.HasLeader = true;
                    tag.TagHeadPosition = headPoint;

                    try
                    {
                        tag.LeaderEndCondition = LeaderEndCondition.Free;
                    }
                    catch
                    {
                    }

                    doc.Regenerate();

                    XYZ finalElbowPoint = elbowPoint;

                    if (context.FlipY)
                    {
                        XYZ shelfVector = headPoint - elbowPoint;

                        if (shelfVector.GetLength() > 1e-9)
                        {
                            XYZ shelfDirNorm = shelfVector.Normalize();
                            double halfWidth = context.FlipY
                                ? context.ShelfLength * 0.5
                                : 0.0;

                            finalElbowPoint = elbowPoint - shelfDirNorm.Multiply(halfWidth);
                        }
                    }

                    try
                    {
                        tag.SetLeaderElbow(placement.Reference, finalElbowPoint);
                    }
                    catch
                    {
                    }

                    try
                    {
                        tag.SetLeaderEnd(placement.Reference, leaderEndPoint);
                    }
                    catch
                    {
                    }
                }

                tx.Commit();
            }

            TaggerSettings settings = context.Settings ?? new TaggerSettings();

            settings.MainLengthMm =
                UnitUtils.ConvertFromInternalUnits(context.MainLength, UnitTypeId.Millimeters);

            settings.AngleDegrees = context.AngleDegrees;
            settings.FlipY = context.FlipY;
            settings.ShelfLengthMm = ShelfLengthConversion.ToVisibleShelfLengthMm(context.ShelfLength);

            if (context.SelectedDuctTagType != null)
            {
                settings.DuctTagName =
                    $"{context.SelectedDuctTagType.FamilyName}:{context.SelectedDuctTagType.Name}";
            }

            if (context.SelectedAirTerminalTagType != null)
            {
                settings.TerminalTagName =
                    $"{context.SelectedAirTerminalTagType.FamilyName}:{context.SelectedAirTerminalTagType.Name}";
            }

            settings.Save();
        }
        finally
        {
            Clear(context);
        }
    }

    private static void ApplyPreviewOverrides(
        View view,
        IEnumerable<ElementId> ids)
    {
        OverrideGraphicSettings ogs = new OverrideGraphicSettings();
        ogs.SetProjectionLineWeight(6);
        ogs.SetProjectionLineColor(new Autodesk.Revit.DB.Color(0, 0, 0));

        foreach (ElementId id in ids)
        {
            view.SetElementOverrides(id, ogs);
        }
    }

    private static Element CreatePreviewCurve(
        Document doc,
        View view,
        XYZ start,
        XYZ end)
    {
        if (start == null || end == null)
        {
            return null;
        }

        if (start.DistanceTo(end) < 1e-9)
        {
            return null;
        }

        Line line = Line.CreateBound(start, end);

        if (view is View3D)
        {
            Plane plane = Plane.CreateByNormalAndOrigin(
                view.ViewDirection.Normalize(),
                start);

            SketchPlane sketchPlane = SketchPlane.Create(doc, plane);
            return doc.Create.NewModelCurve(line, sketchPlane);
        }

        return doc.Create.NewDetailCurve(view, line);
    }

    private static FamilySymbol GetTagTypeForElement(
        Element element,
        FamilySymbol ductTagType,
        FamilySymbol airTerminalTagType)
    {
        if (element?.Category == null)
        {
            return null;
        }

        int categoryId = element.Category.Id.IntegerValue;

        if (categoryId == (int)BuiltInCategory.OST_DuctCurves)
        {
            return ductTagType;
        }

        if (categoryId == (int)BuiltInCategory.OST_DuctTerminal)
        {
            return airTerminalTagType;
        }

        return null;
    }

    public static void Clear(TagPreviewContext context)
    {
        if (context == null || context.Doc == null)
        {
            PreviewIds.Clear();
            return;
        }

        List<ElementId> idsToDelete = PreviewIds
            .Where(id => id != null && id != ElementId.InvalidElementId)
            .Distinct()
            .Where(id => context.Doc.GetElement(id) != null)
            .ToList();

        PreviewIds.Clear();

        if (idsToDelete.Count == 0)
        {
            return;
        }

        using (Transaction tx = new Transaction(context.Doc, "Clear tag preview"))
        {
            tx.Start();
            context.Doc.Delete(idsToDelete);
            tx.Commit();
        }
    }

    private static void GetTransformedPoints(
    TagPreviewContext context,
    XYZ leaderEndPoint,
    out XYZ elbowPoint,
    out XYZ headPoint,
    out XYZ radialDir,
    out XYZ shelfDir)
    {
        XYZ basisX = context.LocalX;
        XYZ basisY = context.LocalY;

        double angle = context.AngleDegrees * Math.PI / 180.0;

        radialDir =
            basisX.Multiply(Math.Cos(angle)) +
            basisY.Multiply(Math.Sin(angle));

        if (radialDir.GetLength() < 1e-9)
        {
            radialDir = basisX;
        }

        radialDir = radialDir.Normalize();

        XYZ viewNormal = context.View.ViewDirection.Normalize();

        if (context.View is View3D)
        {
            // Для 3D ориентируем полку по оси X листа/экрана,
            // а не по мировой оси модели.
            shelfDir = basisY;
        }
        else
        {
            // В обычных 2D-видах сохраняем прежнюю привязку к мировой оси X,
            // но проецируем ее в плоскость текущего вида.
            XYZ worldX = XYZ.BasisX;
            shelfDir = worldX - viewNormal.Multiply(worldX.DotProduct(viewNormal));
        }

        if (shelfDir.GetLength() < 1e-9)
        {
            shelfDir = context.View.RightDirection.Normalize();
        }

        shelfDir = shelfDir.Normalize();

        // Локоть - конец плеча.
        elbowPoint = leaderEndPoint + radialDir.Multiply(context.MainLength);

        double effectiveShelfLength = context.FlipY
            ? context.ShelfLength
            : DefaultHeadOffset;

        // ВАЖНО:
        // headPoint - это центр марки.
        // Пользовательская длина полки используется только для Flip.
        if (context.FlipY)
        {
            headPoint = elbowPoint - shelfDir.Multiply(effectiveShelfLength);
        }
        else
        {
            headPoint = elbowPoint + shelfDir.Multiply(effectiveShelfLength);
        }
    }
}

public class TagPlacementData
{
    public Reference Reference
    {
        get;
    }

    public Element Element
    {
        get;
    }

    public XYZ Center
    {
        get;
    }

    public double Projection
    {
        get;
    }

    public TagPlacementData(
        Reference reference,
        Element element,
        XYZ center,
        double projection)
    {
        Reference = reference;
        Element = element;
        Center = center;
        Projection = projection;
    }
}

public class MepTaggableSelectionFilter : ISelectionFilter
{
    public bool AllowElement(Element element)
    {
        if (element?.Category == null)
        {
            return false;
        }

        int categoryId = element.Category.Id.IntegerValue;

        return categoryId == (int)BuiltInCategory.OST_DuctCurves
            || categoryId == (int)BuiltInCategory.OST_DuctTerminal;
    }

    public bool AllowReference(Reference reference, XYZ position)
    {
        return true;
    }
}

public class TaggerSettings
{
    public string DuctTagName
    {
        get;
        set;
    }

    public string TerminalTagName
    {
        get;
        set;
    }

    public double MainLengthMm
    {
        get;
        set;
    }

    public double AngleDegrees
    {
        get;
        set;
    }

    public bool FlipY
    {
        get;
        set;
    }

    public double ShelfLengthMm
    {
        get;
        set;
    }

    public double? PreviewWindowLeft
    {
        get;
        set;
    }

    public double? PreviewWindowTop
    {
        get;
        set;
    }

    public double? PickerWindowLeft
    {
        get;
        set;
    }

    public double? PickerWindowTop
    {
        get;
        set;
    }

    private static string FilePath =>
        Path.Combine(Path.GetTempPath(), "DuctTaggerSettings.json");

    public static TaggerSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return GetDefault();
            }

            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<TaggerSettings>(json) ?? GetDefault();
        }
        catch
        {
            return GetDefault();
        }
    }

    public void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true
            });

            File.WriteAllText(FilePath, json);
        }
        catch
        {
        }
    }

    private static TaggerSettings GetDefault()
    {
        return new TaggerSettings
        {
            MainLengthMm = 300,
            ShelfLengthMm = 1200,
            AngleDegrees = 0,
            FlipY = false
        };
    }
}

public class TagTypePickerWindow : Window
{
    private readonly WpfComboBox _comboBox;
    private readonly TaggerSettings? _settings;
    private readonly Action<FamilySymbol> _onCompleted;
    private bool _completed;

    public TagTypePickerWindow(
        List<FamilySymbol> tagTypes,
        string title,
        string selectedKey,
        TaggerSettings settings,
        Action<FamilySymbol> onCompleted)
    {
        _settings = settings;
        _onCompleted = onCompleted;

        Title = title;
        Width = 400;
        Height = 180;
        ApplySavedPosition(
            _settings?.PickerWindowLeft,
            _settings?.PickerWindowTop);
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        Background = System.Windows.Media.Brushes.Transparent;

        WpfBorder mainBorder = new WpfBorder
        {
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.White),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(200, 200, 200)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12)
        };

        WpfGrid grid = new WpfGrid();

        grid.RowDefinitions.Add(new WpfRowDefinition());
        grid.RowDefinitions.Add(new WpfRowDefinition());
        grid.RowDefinitions.Add(new WpfRowDefinition());

        WpfTextBlock titleText = new WpfTextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 8)
        };
        titleText.MouseLeftButtonDown += OnTitleBarMouseLeftButtonDown;
        WpfGrid.SetRow(titleText, 0);
        grid.Children.Add(titleText);

        List<Item> items = tagTypes
            .Select(x => new Item(x))
            .ToList();

        _comboBox = new WpfComboBox
        {
            ItemsSource = items,
            DisplayMemberPath = "Name",
            Padding = new Thickness(6, 4, 6, 4)
        };
        _comboBox.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(4));

        int selectedIndex = items.FindIndex(x => x.Key == selectedKey);
        _comboBox.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;

        WpfGrid.SetRow(_comboBox, 1);
        grid.Children.Add(_comboBox);

        WpfWrapPanel panel = new WpfWrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };

        WpfButton ok = new WpfButton
        {
            Content = "OK",
            Width = 80,
            IsDefault = true
        };
        ButtonStyleHelper.ApplyRoundedStyle(ok);
        ok.Click += (s, e) =>
        {
            Complete(GetSelectedSymbol());
        };

        WpfButton cancel = new WpfButton
        {
            Content = "Cancel",
            Width = 80,
            IsCancel = true
        };
        ButtonStyleHelper.ApplyRoundedStyle(cancel);
        cancel.Click += (s, e) =>
        {
            Complete(null);
        };

        panel.Children.Add(ok);
        panel.Children.Add(cancel);

        WpfGrid.SetRow(panel, 2);
        grid.Children.Add(panel);

        mainBorder.Child = grid;
        Content = mainBorder;

        Closed += (s, e) =>
        {
            SaveWindowPosition();

            if (!_completed)
            {
                _onCompleted?.Invoke(null);
            }
        };
    }

    private void OnTitleBarMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch
        {
        }
    }

    public static void ShowPicker(
        List<FamilySymbol> tagTypes,
        string title,
        string selectedKey,
        TaggerSettings settings,
        Action<FamilySymbol> onCompleted)
    {
        TagTypePickerWindow window = new TagTypePickerWindow(tagTypes, title, selectedKey, settings, onCompleted);
        window.Show();
    }

    private void SaveWindowPosition()
    {
        if (_settings == null)
        {
            return;
        }

        _settings.PickerWindowLeft = Left;
        _settings.PickerWindowTop = Top;
        _settings.Save();
    }

    private void ApplySavedPosition(double? left, double? top)
    {
        if (left is not double savedLeft || top is not double savedTop)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        if (double.IsNaN(savedLeft)
            || double.IsInfinity(savedLeft)
            || double.IsNaN(savedTop)
            || double.IsInfinity(savedTop))
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = savedLeft;
        Top = savedTop;
    }

    private FamilySymbol GetSelectedSymbol()
    {
        Item item = _comboBox.SelectedItem as Item;
        return item?.Symbol;
    }

    private void Complete(FamilySymbol symbol)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        Close();
        _onCompleted?.Invoke(symbol);
    }

    private class Item
    {
        public FamilySymbol Symbol
        {
            get;
        }

        public string Name
        {
            get;
        }

        public string Key
        {
            get;
        }

        public Item(FamilySymbol symbol)
        {
            Symbol = symbol;
            Name = $"{symbol.FamilyName} : {symbol.Name}";
            Key = $"{symbol.FamilyName}:{symbol.Name}";
        }
    }
}

public static class ButtonStyleHelper
{
    public static void ApplyRoundedStyle(WpfButton button)
    {
        var style = new System.Windows.Style(typeof(WpfButton));
        
        var bgSetter = new System.Windows.Setter(
            System.Windows.Controls.Control.BackgroundProperty,
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(240, 240, 240)));
        style.Setters.Add(bgSetter);
        
        var borderBrushSetter = new System.Windows.Setter(
            System.Windows.Controls.Control.BorderBrushProperty,
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(180, 180, 180)));
        style.Setters.Add(borderBrushSetter);
        
        var borderThicknessSetter = new System.Windows.Setter(
            System.Windows.Controls.Control.BorderThicknessProperty,
            new Thickness(1));
        style.Setters.Add(borderThicknessSetter);
        
        var paddingSetter = new System.Windows.Setter(
            System.Windows.Controls.Control.PaddingProperty,
            new Thickness(8, 4, 8, 4));
        style.Setters.Add(paddingSetter);
        
        var cornerRadiusSetter = new System.Windows.Setter(
            System.Windows.Controls.Border.CornerRadiusProperty,
            new CornerRadius(4));
        style.Setters.Add(cornerRadiusSetter);
        
        button.Style = style;
    }
}
