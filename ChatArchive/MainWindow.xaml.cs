using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ChatArchive;

public sealed partial class MainWindow : Window
{
    private readonly AdjustableBackdrop acrylicBackdrop = new(useMica: false);
    private readonly AdjustableBackdrop micaBackdrop = new(useMica: true);

    private readonly AdjustableBackdrop thinBackdrop = new(useMica: false, acrylicKind: DesktopAcrylicKind.Thin);
    private bool loadingThinSettings;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DemoTitleBar);

        var caption = AppWindow.TitleBar;
        caption.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        caption.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;

        TintSlider.ValueChanged += (_, _) => UpdateOpacity();
        LuminositySlider.ValueChanged += (_, _) => UpdateOpacity();
        MicaTintSlider.ValueChanged += (_, _) => UpdateOpacity();
        MicaLuminositySlider.ValueChanged += (_, _) => UpdateOpacity();
        TitleBarSurfaceSwitch.Toggled += (_, _) =>
            TitleBarSurface.Visibility = TitleBarSurfaceSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
        MaterialSelector.SelectionChanged += (_, _) => ApplyMaterial();
        ThinTintSlider.ValueChanged += (_, _) => SaveThinSettings();
        ThinLuminositySlider.ValueChanged += (_, _) => SaveThinSettings();
        ThinTintPicker.ColorChanged += (_, _) => SaveThinSettings();
        ThinFallbackPicker.ColorChanged += (_, _) => SaveThinSettings();
        ArchiveLogSwitch.Toggled += ArchiveLogToggled;
        ArchivePage.SizeChanged += ResizeArchiveLog;
        ArchiveForm.SizeChanged += ResizeArchiveLog;
        UpdateOpacity();
        ApplyMaterial();
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(
            Math.Min((int)(800 * scale), workArea.Width),
            Math.Min((int)(560 * scale), workArea.Height)));
        AppWindow.Closing += OnWindowClosing;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(IntPtr window);

    private void UpdateOpacity()
    {
        acrylicBackdrop.SetOpacity((float)(TintSlider.Value / 100), (float)(LuminositySlider.Value / 100));
        micaBackdrop.SetOpacity((float)(MicaTintSlider.Value / 100), (float)(MicaLuminositySlider.Value / 100));
    }

    private void ApplyMaterial()
    {
        bool useMica = MaterialSelector.SelectedIndex == 1;
        bool useThin = MaterialSelector.SelectedIndex == 2;
        bool acrylicSupported = DesktopAcrylicController.IsSupported();
        AcrylicSettings.Visibility = !useMica && !useThin ? Visibility.Visible : Visibility.Collapsed;
        MicaSettings.Visibility = useMica ? Visibility.Visible : Visibility.Collapsed;
        ThinSettings.Visibility = useThin && acrylicSupported ? Visibility.Visible : Visibility.Collapsed;
        SystemBackdrop = MaterialSelector.SelectedIndex switch
        {
            1 => MicaController.IsSupported() ? micaBackdrop : new MicaBackdrop(),
            2 when acrylicSupported => thinBackdrop,
            _ => acrylicSupported ? acrylicBackdrop : new DesktopAcrylicBackdrop()
        };
        if (useThin && thinBackdrop.ReadAcrylicAppearance() is { } appearance)
        {
            loadingThinSettings = true;
            try
            {
                ThinTintSlider.Value = System.Math.Round(appearance.TintOpacity * 100);
                ThinLuminositySlider.Value = System.Math.Round(appearance.LuminosityOpacity * 100);
                ThinTintPicker.Color = appearance.TintColor;
                ThinFallbackPicker.Color = appearance.FallbackColor;
            }
            finally
            {
                loadingThinSettings = false;
            }
        }
    }

    private void SaveThinSettings()
    {
        if (loadingThinSettings || SystemBackdrop != thinBackdrop)
            return;

        thinBackdrop.SetAcrylicAppearance(new AcrylicAppearance(
            (float)(ThinTintSlider.Value / 100),
            (float)(ThinLuminositySlider.Value / 100),
            ThinTintPicker.Color,
            ThinFallbackPicker.Color));
    }

    private readonly record struct AcrylicAppearance(
        float TintOpacity, float LuminosityOpacity, Windows.UI.Color TintColor, Windows.UI.Color FallbackColor);

    private sealed class AdjustableBackdrop(bool useMica, DesktopAcrylicKind? acrylicKind = null) : SystemBackdrop
    {
        private ISystemBackdropControllerWithTargets? controller;
        private float tintOpacity;
        private float luminosityOpacity;
        private AcrylicAppearance? acrylicAppearance;

        public AcrylicAppearance? ReadAcrylicAppearance() =>
            controller is DesktopAcrylicController acrylic
                ? new AcrylicAppearance(acrylic.TintOpacity, acrylic.LuminosityOpacity, acrylic.TintColor, acrylic.FallbackColor)
                : acrylicAppearance;

        public void SetAcrylicAppearance(AcrylicAppearance appearance)
        {
            acrylicAppearance = appearance;
            if (controller is DesktopAcrylicController acrylic)
            {
                acrylic.TintColor = appearance.TintColor;
                acrylic.FallbackColor = appearance.FallbackColor;
                acrylic.TintOpacity = appearance.TintOpacity;
                acrylic.LuminosityOpacity = appearance.LuminosityOpacity;
            }
        }

        public void SetOpacity(float tint, float luminosity)
        {
            tintOpacity = tint;
            luminosityOpacity = luminosity;

            switch (controller)
            {
                case DesktopAcrylicController acrylic:
                    acrylic.TintOpacity = tint;
                    acrylic.LuminosityOpacity = luminosity;
                    break;
                case MicaController mica:
                    mica.TintOpacity = tint;
                    mica.LuminosityOpacity = luminosity;
                    break;
            }
        }

        protected override void OnTargetConnected(
            ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);

            controller = useMica ? new MicaController() : new DesktopAcrylicController();
            if (acrylicKind is { } kind && controller is DesktopAcrylicController acrylic)
                acrylic.Kind = kind;
            else
                SetOpacity(tintOpacity, luminosityOpacity);
            controller.AddSystemBackdropTarget(connectedTarget);
            controller.SetSystemBackdropConfiguration(
                GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot));
            if (acrylicAppearance is { } appearance)
                SetAcrylicAppearance(appearance);
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            (controller as System.IDisposable)?.Dispose();
            controller = null;
            base.OnTargetDisconnected(disconnectedTarget);
        }
    }
}
