using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AutoClicker.Core;
using AutoClicker.Input;
using AutoClicker.Native;
using AutoClicker.Views;

namespace AutoClicker;

/// <summary>
/// Hauptfenster des AutoClickers: AN/AUS-Schalter mit Live-Status, Profilverwaltung und
/// alle Einstellungen des aktiven Profils (Auslöser, Ziel, Modus, Tempo, Klick, Position,
/// Not-Aus). Änderungen werden sofort ins Profilobjekt geschrieben, an den
/// <see cref="ClickerController"/> weitergereicht und entprellt (500 ms) automatisch
/// in die Einstellungsdatei gespeichert.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>Deutsche Zahlenformatierung (Komma als Dezimaltrennzeichen).</summary>
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    private readonly AppSettings _settings;
    private readonly ClickerController _controller;

    /// <summary>true, solange die Oberfläche aus den Einstellungen befüllt wird →
    /// keine Änderungs-Handler ausführen.</summary>
    private bool _loading;

    /// <summary>Entprell-Timer: startet neu bei jeder Änderung, speichert einmal nach 500 ms.</summary>
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>Liest Zustand und Klickzähler des Controllers (100 ms).</summary>
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    /// <summary>Blendet das Not-Aus-Banner nach 3 s wieder aus.</summary>
    private readonly DispatcherTimer _bannerTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    /// <summary>Private, unversperrte Kopie der Puls-Animation aus den Ressourcen.</summary>
    private Storyboard? _pulse;
    private bool _pulseActive;

    public MainWindow()
    {
        InitializeComponent();

        // Zielhoehe fuer 1080p mit 125-150 % Skalierung: vom Arbeitsbereich (inkl. Taskleiste)
        // 40 px frei lassen, aber nie hoeher als 780 und nie unter MinHeight.
        Height = Math.Clamp(SystemParameters.WorkArea.Height - 40, MinHeight, 780);

        _settings = SettingsStore.Load();
        _controller = new ClickerController(); // im UI-Thread: merkt sich den UI-Kontext

        _controller.StateChanged += OnControllerStateChanged;
        _controller.EmergencyStopTriggered += OnEmergencyStopTriggered;

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };
        _statusTimer.Tick += (_, _) =>
        {
            try { UpdateStatusDisplay(); }
            catch { /* Dispatcher nimmt nichts mehr an → egal */ }
        };
        _bannerTimer.Tick += (_, _) =>
        {
            _bannerTimer.Stop();
            EmergencyBanner.Visibility = Visibility.Collapsed;
        };

        LoadUiFromSettings();
        RestoreWindowPosition();

        VersionText.Text = "Version " + ReadVersionString();
        _statusTimer.Start();

        SourceInitialized += OnSourceInitializedHandler;
        Closing += OnClosingHandler;
    }

    // ---------------------------------------------------------------------------
    // Aktives Profil
    // ---------------------------------------------------------------------------

    /// <summary>Das gerade aktive Profil; fällt auf das erste zurück, falls die Auswahl fehlt.</summary>
    private ClickerProfile ActiveProfile
    {
        get
        {
            ClickerProfile? profile = _settings.Profiles.Find(p => p.Name == _settings.ActiveProfileName);
            if (profile is null)
            {
                profile = _settings.Profiles.Count > 0 ? _settings.Profiles[0] : new ClickerProfile();
                _settings.ActiveProfileName = profile.Name;
                if (!_settings.Profiles.Contains(profile))
                    _settings.Profiles.Add(profile);
            }
            return profile;
        }
    }

    // ---------------------------------------------------------------------------
    // Oberfläche aus den Einstellungen befüllen
    // ---------------------------------------------------------------------------

    /// <summary>Setzt alle Bedienelemente auf den Stand von <see cref="_settings"/> (ohne Auslösen der Handler).</summary>
    private void LoadUiFromSettings()
    {
        _loading = true;
        try
        {
            ClickerProfile prof = ActiveProfile;

            // Profil
            ProfileBox.ItemsSource = _settings.Profiles.Select(p => p.Name).ToList();
            ProfileBox.SelectedItem = _settings.ActiveProfileName;
            DeleteProfileButton.IsEnabled = _settings.Profiles.Count > 1;

            // Tasten
            TriggerButton.Content = prof.Trigger.DisplayName;
            TargetButton.Content = prof.Target.DisplayName;
            ModeHoldRadio.IsChecked = prof.Mode == ClickerMode.Hold;
            ModeToggleRadio.IsChecked = prof.Mode == ClickerMode.Toggle;
            BlockTriggerCheck.IsChecked = prof.BlockTrigger;

            // Tempo
            SpeedMsRadio.IsChecked = !prof.UseCps;
            SpeedCpsRadio.IsChecked = prof.UseCps;
            SpeedBox.Text = prof.UseCps
                ? (1000.0 / prof.IntervalMs).ToString("0.##", De)
                : prof.IntervalMs.ToString("0.##", De);
            SetInvalid(SpeedBox, SpeedError, null);
            RandomizeCheck.IsChecked = prof.RandomizeEnabled;
            RandomizeSlider.IsEnabled = prof.RandomizeEnabled;
            RandomizeSlider.Value = Math.Clamp(prof.RandomizePercent, 0, 50);
            RandomizeText.Text = $"±{prof.RandomizePercent} %";

            // Klick
            TypeSingleRadio.IsChecked = prof.ClickType == ClickType.Single;
            TypeDoubleRadio.IsChecked = prof.ClickType == ClickType.Double;
            RepeatInfiniteRadio.IsChecked = prof.RepeatMode == RepeatMode.Infinite;
            RepeatCountRadio.IsChecked = prof.RepeatMode == RepeatMode.Count;
            CountBox.IsEnabled = prof.RepeatMode == RepeatMode.Count;
            CountBox.Text = prof.RepeatCount.ToString(De);
            SetInvalid(CountBox, CountError, null);

            // Position
            PosCurrentRadio.IsChecked = prof.PositionMode == PositionMode.Current;
            PosFixedRadio.IsChecked = prof.PositionMode == PositionMode.Fixed;
            UpdateFixedPosText();

            // Not-Aus & Fenster
            StopKeyButton.Content = _settings.EmergencyStopKey.DisplayName;
            EmergencyKeyText.Text = "Not-Aus: " + _settings.EmergencyStopKey.DisplayName;
            TopmostCheck.IsChecked = _settings.AlwaysOnTop;
            Topmost = _settings.AlwaysOnTop;

            // Abhängige Anzeigen (Mausrad-Hinweis, Blockier-Hinweis, Position nur bei Maus-Zielen)
            RefreshTriggerDependentUi();
            UpdateSpeedInfo();
            UpdateStatusDisplay();
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Erneuert Modus-Hinweis/-Radio, Blockier-Checkbox und die Positionskarte nach Schlüsseländerungen.</summary>
    private void RefreshTriggerDependentUi()
    {
        ClickerProfile prof = ActiveProfile;

        // Mausrad-Auslöser kann nicht gehalten werden → erzwingt Umschalten.
        bool wheel = prof.Trigger.IsWheel;
        ModeHoldRadio.IsEnabled = !wheel;
        if (wheel)
        {
            ModeToggleRadio.IsChecked = true;
            ModeHint.Text = "Das Mausrad kann man nicht halten – es wird Umschalten verwendet.";
        }
        else
        {
            ModeHint.Text = prof.Mode == ClickerMode.Hold
                ? "Klickt, solange du den Auslöser gedrückt hältst."
                : "Einmal drücken = Start, nochmal = Stopp.";
        }

        // Auslöser == Ziel → Auslöser wird immer abgefangen (Checkbox fest an).
        bool same = prof.Trigger == prof.Target;
        if (same)
        {
            BlockTriggerCheck.IsChecked = true;
            prof.BlockTrigger = true;
        }
        else
        {
            BlockTriggerCheck.IsChecked = prof.BlockTrigger;
        }
        BlockTriggerCheck.IsEnabled = !same;
        BlockHint.Visibility = same ? Visibility.Visible : Visibility.Collapsed;

        // Feste Position ergibt nur bei Maus-Zielen Sinn.
        bool mouseTarget = prof.Target.IsWheel || prof.Target.IsMouseButton;
        PositionBody.IsEnabled = mouseTarget;
        PositionHint.Visibility = mouseTarget ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------------------------------------------------------------------------
    // Fenster-Lebenszyklus
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Fensterposition wiederherstellen – übernommen, wenn die Titelleiste sichtbar ist,
    /// also ein 200×40-Rechteck oben links am gespeicherten Ort vollständig im virtuellen
    /// Bildschirm (alle Monitore) liegt. Sonst wie beim ersten Start zentriert.
    /// </summary>
    private void RestoreWindowPosition()
    {
        if (_settings.WindowLeft is not double left || _settings.WindowTop is not double top)
            return; // CenterScreen bleibt eingestellt

        // Virtueller Bildschirm = Gesamte aller Monitore, in WPF-Einheiten.
        double vsLeft = SystemParameters.VirtualScreenLeft;
        double vsTop = SystemParameters.VirtualScreenTop;
        double vsRight = vsLeft + SystemParameters.VirtualScreenWidth;
        double vsBottom = vsTop + SystemParameters.VirtualScreenHeight;

        const double tolerance = 0.5; // Rundung bei DPI-Umrechnung
        // Titelleiste (200×40 oben links) muss komplett auf einem Monitor liegen,
        // damit das Fenster sicher wieder gegriffen werden kann.
        bool titleBarVisible = left >= vsLeft - tolerance && top >= vsTop - tolerance
            && left + 200 <= vsRight + tolerance
            && top + 40 <= vsBottom + tolerance;
        if (!titleBarVisible)
            return; // Titelleiste nicht sichtbar → wie beim ersten Start zentriert

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
    }

    /// <summary>Dunkle Titelleiste, eigenes HWND an den Controller und Hooks starten.</summary>
    private void OnSourceInitializedHandler(object? sender, EventArgs e)
    {
        WindowTheme.ApplyDarkTitleBar(this);
        _controller.OwnWindowHandle = new WindowInteropHelper(this).Handle;
        _controller.EmergencyStopKey = _settings.EmergencyStopKey;
        _controller.UpdateProfile(ActiveProfile);

        try
        {
            _controller.Start();
        }
        catch (Exception ex)
        {
            // App bleibt bedienbar; ohne Hooks ist nur der Auslöser taub.
            MessageBox.Show(this, "Eingaben konnten nicht überwacht werden: " + ex.Message,
                "AutoClicker", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        UpdateStatusDisplay();
    }

    private void OnClosingHandler(object? sender, CancelEventArgs e)
    {
        _saveTimer.Stop();
        _statusTimer.Stop();
        _bannerTimer.Stop();

        // Fensterposition sofort mit speichern.
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        SaveNow();

        _controller.CancelCapture(); // laufende Erfassung mit null beenden
        _controller.Dispose();
    }

    // ---------------------------------------------------------------------------
    // Mausrad: scrollt die Seite immer weiter
    // ---------------------------------------------------------------------------

    /// <summary>
    /// TextBoxen, geschlossene ComboBoxen und Slider wuerden das Mausrad selbst schlucken
    /// (Ziffern blaettern, Eintrag wechseln, Wert aendern) – die Seite soll dort trotzdem
    /// scrollen. Eine Raste (Delta 120) scrollt etwa 48 px. Eine offene ComboBox darf ihr
    /// Popup weiterhin normal scrollen (eigener Visual-Tree, kommt hier gar nicht an).
    /// </summary>
    private void PageScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled)
            return;

        // Vom Ereignisursprung aufwaerts suchen: steckt ein "Rad-Schlucker" in der Seite?
        DependencyObject? current = e.OriginalSource as DependencyObject;
        while (current is not null)
        {
            if (ReferenceEquals(current, PageScroll))
                return; // Seite erreicht, nichts im Weg -> WPF scrollt wie ueblich

            bool pageShouldScroll = current switch
            {
                TextBox => true,
                Slider => true,
                ComboBox box => !box.IsDropDownOpen,
                _ => false,
            };
            if (pageShouldScroll)
            {
                PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset - e.Delta * 0.4);
                e.Handled = true;
                return;
            }

            current = GetVisualOrLogicalParent(current);
        }
    }

    /// <summary>Eltern-Knoten eines Visuals oder eines Content-Elements (z. B. Run in einem TextBlock).</summary>
    private static DependencyObject? GetVisualOrLogicalParent(DependencyObject element)
    {
        if (element is Visual or Visual3D)
            return VisualTreeHelper.GetParent(element);
        return (element as FrameworkContentElement)?.Parent;
    }

    // ---------------------------------------------------------------------------
    // Statusanzeige (Schalter, Text, Puls, Zähler, Banner)
    // ---------------------------------------------------------------------------

    private void OnControllerStateChanged()
    {
        try
        {
            SyncPowerSwitch();
            UpdateStatusDisplay();
        }
        catch
        {
            // Dispatcher beim Herunterfahren → Anzeige egal.
        }
    }

    private void OnEmergencyStopTriggered()
    {
        try
        {
            EmergencyBanner.Visibility = Visibility.Visible;
            _bannerTimer.Stop();
            _bannerTimer.Start();
        }
        catch
        {
            // Dispatcher beim Herunterfahren → egal.
        }
    }

    /// <summary>100-ms-Tick und Zustandswechsel laufen beide hier auf.</summary>
    private void UpdateStatusDisplay()
    {
        ClickerState state = _controller.State;
        switch (state)
        {
            case ClickerState.Armed:
                StatusText.Text = "Bereit – drücke " + ActiveProfile.Trigger.DisplayName;
                StatusText.Foreground = ThemeBrush("OnBrush");
                StopPulse();
                break;
            case ClickerState.Clicking:
                StatusText.Text = "KLICKT";
                StatusText.Foreground = ThemeBrush("OnBrush");
                StartPulse();
                break;
            default: // Off
                StatusText.Text = "AUS";
                StatusText.Foreground = ThemeBrush("SubtleTextBrush");
                StopPulse();
                break;
        }

        long count = _controller.ClickCount;
        ClickCountText.Text = count.ToString("N0", De) + " Klicks";
        ClickCountText.Visibility = count > 0 || state == ClickerState.Clicking
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void StartPulse()
    {
        if (_pulseActive)
            return;
        try
        {
            if (_pulse is null)
            {
                _pulse = (Storyboard)((Storyboard)Resources["PulseStoryboard"]).Clone();
                Storyboard.SetTarget(_pulse, StatusText);
                Storyboard.SetTargetProperty(_pulse, new PropertyPath(UIElement.OpacityProperty));
            }
            StatusText.BeginStoryboard(_pulse);
            _pulseActive = true;
        }
        catch
        {
            // Animation ist nur Schmuck – nie daran scheitern.
        }
    }

    private void StopPulse()
    {
        if (!_pulseActive || _pulse is null)
            return;
        try
        {
            _pulse.Stop(StatusText);
            StatusText.BeginAnimation(UIElement.OpacityProperty, null); // Wert zurück auf 1
        }
        catch
        {
            // siehe oben
        }
        _pulseActive = false;
    }

    /// <summary>Brush aus den (Anwendungs-)Ressourcen, mit Ausweichfarbe.</summary>
    private Brush ThemeBrush(string key)
        => TryFindResource(key) as Brush
           ?? Application.Current?.TryFindResource(key) as Brush
           ?? Brushes.Gray;

    // ---------------------------------------------------------------------------
    // AN/AUS-Schalter
    // ---------------------------------------------------------------------------

    private void PowerButton_Checked(object sender, RoutedEventArgs e) => SetArmedFromSwitch();

    private void PowerButton_Unchecked(object sender, RoutedEventArgs e) => SetArmedFromSwitch();

    private void SetArmedFromSwitch()
    {
        if (_loading)
            return;
        bool armed = PowerButton.IsChecked == true;
        PowerButton.Content = armed ? "AN" : "AUS";
        _controller.Armed = armed;
    }

    /// <summary>Synchronisiert den Schalter mit dem Controller (z. B. nach Not-Aus), ohne Feedback-Schleife.</summary>
    private void SyncPowerSwitch()
    {
        bool armed = _controller.Armed;
        if (PowerButton.IsChecked != armed)
        {
            _loading = true;
            try
            {
                PowerButton.IsChecked = armed;
                PowerButton.Content = armed ? "AN" : "AUS";
            }
            finally
            {
                _loading = false;
            }
        }
    }

    // ---------------------------------------------------------------------------
    // Profil-Karte
    // ---------------------------------------------------------------------------

    private void ProfileBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileBox.SelectedItem is not string name)
            return;
        if (name == _settings.ActiveProfileName)
            return;

        // Während des Klickens erst deaktivieren, dann wechseln.
        if (_controller.State == ClickerState.Clicking)
            _controller.Armed = false;

        _settings.ActiveProfileName = name;
        _controller.UpdateProfile(ActiveProfile);
        LoadUiFromSettings();
        ScheduleSave();
    }

    private void NewProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        string name = AskUniqueName("Neues Profil", "Neues Profil");
        if (name.Length == 0)
            return;

        ClickerProfile copy = ActiveProfile.Clone();
        copy.Name = name;

        if (_controller.State == ClickerState.Clicking)
            _controller.Armed = false;

        _settings.Profiles.Add(copy);
        _settings.ActiveProfileName = name;
        _controller.UpdateProfile(copy);
        LoadUiFromSettings();
        ScheduleSave();
    }

    private void RenameProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        ClickerProfile prof = ActiveProfile;
        string oldName = prof.Name;
        string name = AskUniqueName("Profil umbenennen", oldName, allowSame: true);
        if (name.Length == 0 || name == oldName)
            return;

        prof.Name = name;
        _settings.ActiveProfileName = name;
        LoadUiFromSettings();
        ScheduleSave();
    }

    private void DeleteProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings.Profiles.Count <= 1)
            return;

        ClickerProfile prof = ActiveProfile;
        if (MessageBox.Show(this, $"Profil „{prof.Name}“ wirklich löschen?", "Profil löschen",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        if (_controller.State == ClickerState.Clicking)
            _controller.Armed = false;

        _settings.Profiles.Remove(prof);
        _settings.ActiveProfileName = _settings.Profiles[0].Name;
        _controller.UpdateProfile(ActiveProfile);
        LoadUiFromSettings();
        ScheduleSave();
    }

    /// <summary>Frägt über den Namedialog nach einem Profilnamen; "" bei Abbruch oder Doppelname.</summary>
    private string AskUniqueName(string title, string initial, bool allowSame = false)
    {
        string name = (NameDialog.Ask(this, title, "Name:", initial) ?? "").Trim();
        if (name.Length == 0)
            return "";
        if (allowSame && name == ActiveProfile.Name)
            return name;
        if (_settings.Profiles.Any(p => p.Name == name))
        {
            MessageBox.Show(this, "Es gibt bereits ein Profil mit diesem Namen.", "AutoClicker",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return "";
        }
        return name;
    }

    // ---------------------------------------------------------------------------
    // Tasten-Karte (Auslöser, Ziel, Modus, Blockieren)
    // ---------------------------------------------------------------------------

    private async void TriggerButton_Click(object sender, RoutedEventArgs e) => await RunKeyCaptureAsync(
        TriggerButton,
        current: () => ActiveProfile.Trigger,
        validate: key => key == _settings.EmergencyStopKey
            ? "Das ist die Not-Aus-Taste. Bitte eine andere Taste wählen."
            : null,
        accept: key =>
        {
            ClickerProfile prof = ActiveProfile;
            prof.Trigger = key;
            if (key.IsWheel)
                prof.Mode = ClickerMode.Toggle; // Mausrad hat kein Halten
            _controller.UpdateProfile(prof);
            ScheduleSave();
            RefreshTriggerDependentUi();
        });

    private async void TargetButton_Click(object sender, RoutedEventArgs e) => await RunKeyCaptureAsync(
        TargetButton,
        current: () => ActiveProfile.Target,
        validate: _ => null,
        accept: key =>
        {
            ClickerProfile prof = ActiveProfile;
            prof.Target = key;
            _controller.UpdateProfile(prof);
            ScheduleSave();
            RefreshTriggerDependentUi();
        });

    /// <summary>
    /// Gemeinsamer Ablauf einer Tasten-Erfassung: Schalter vorübergehend AUS, Button sperren,
    /// Hinweistext zeigen, auf die Taste warten, Ergebnis prüfen/übernehmen, alles zurücksetzen.
    /// </summary>
    private async Task RunKeyCaptureAsync(Button button, Func<InputKey> current,
        Func<InputKey, string?> validate, Action<InputKey> accept)
    {
        bool wasArmed = _controller.Armed;
        if (wasArmed)
            _controller.Armed = false; // während der Zuweisung ist der Autoclicker inaktiv

        button.IsEnabled = false; // kein Doppelstart möglich
        button.Content = "Taste drücken … (Esc = Abbrechen)";
        try
        {
            InputKey? key = await _controller.CaptureKeyAsync();
            if (key is null)
                return; // Abbruch (Esc, ersetzt oder Fenster zu) → alter Text gilt

            string? error = validate(key);
            if (error is not null)
            {
                if (IsVisible) // nach Fenster-Schließen kein Dialog mehr
                    MessageBox.Show(this, error, "AutoClicker",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                accept(key);
            }
        }
        catch
        {
            // UI nimmt nichts mehr an (Herunterfahren) → Erfassungsergebnis verwerfen.
        }
        finally
        {
            try
            {
                button.Content = current().DisplayName; // übernommener oder alter Text
                button.IsEnabled = true;
                if (wasArmed)
                    _controller.Armed = true;
            }
            catch
            {
                // dito
            }
        }
    }

    private void ModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        ClickerProfile prof = ActiveProfile;
        if (ModeHoldRadio.IsChecked == true)
            prof.Mode = ClickerMode.Hold;
        else if (ModeToggleRadio.IsChecked == true)
            prof.Mode = ClickerMode.Toggle;

        _controller.UpdateProfile(prof);
        RefreshTriggerDependentUi();
        ScheduleSave();
    }

    private void BlockTriggerCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        ClickerProfile prof = ActiveProfile;
        prof.BlockTrigger = BlockTriggerCheck.IsChecked == true;
        _controller.UpdateProfile(prof);
        ScheduleSave();
    }

    // ---------------------------------------------------------------------------
    // Tempo-Karte
    // ---------------------------------------------------------------------------

    private void SpeedUnitRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        ClickerProfile prof = ActiveProfile;
        bool useCps = SpeedCpsRadio.IsChecked == true;
        if (prof.UseCps == useCps)
            return;

        prof.UseCps = useCps;

        // Wert in der neuen Einheit anzeigen (ohne Validierungs-Handler auszulösen).
        _loading = true;
        SpeedBox.Text = useCps
            ? (1000.0 / prof.IntervalMs).ToString("0.##", De)
            : prof.IntervalMs.ToString("0.##", De);
        _loading = false;

        UpdateSpeedInfo();
        ScheduleSave();
    }

    private void SpeedBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
            return;

        ClickerProfile prof = ActiveProfile;
        bool ok = TryParseSpeed(SpeedBox.Text, prof.UseCps, out double ms);
        SetInvalid(SpeedBox, SpeedError, ok ? null
            : prof.UseCps
                ? "Ungültig – erlaubt sind 0,01 bis 1000 Klicks pro Sekunde."
                : "Ungültig – erlaubt sind 1 bis 3.600.000 Millisekunden.");
        if (!ok)
            return; // Profil behält den letzten gültigen Wert

        prof.IntervalMs = ms;
        _controller.UpdateProfile(prof);
        UpdateSpeedInfo();
        ScheduleSave();
    }

    /// <summary>Tempostext (deutsches Komma oder Punkt) lesen und in Millisekunden umrechnen.</summary>
    private static bool TryParseSpeed(string text, bool useCps, out double ms)
    {
        ms = 0;
        string clean = (text ?? "").Trim().Replace('.', ',');
        if (!double.TryParse(clean, NumberStyles.Float, De, out double value))
            return false;

        if (useCps)
        {
            if (value < 0.01 || value > 1000)
                return false;
            ms = 1000.0 / value;
        }
        else
        {
            if (value < 1 || value > 3_600_000)
                return false;
            ms = value;
        }
        ms = Math.Clamp(ms, 1, 3_600_000);
        return true;
    }

    /// <summary>Live-Anzeige neben dem Tempostext und Warnung bei sehr schnellen Intervallen.</summary>
    private void UpdateSpeedInfo()
    {
        ClickerProfile prof = ActiveProfile;
        double ms = prof.IntervalMs;
        SpeedInfo.Text = prof.UseCps
            ? "= " + ms.ToString("0.##", De) + " ms"
            : "≈ " + (1000.0 / ms).ToString("0.##", De) + " Klicks/s";
        SpeedWarn.Visibility = ms < 10 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RandomizeCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        ClickerProfile prof = ActiveProfile;
        prof.RandomizeEnabled = RandomizeCheck.IsChecked == true;
        RandomizeSlider.IsEnabled = prof.RandomizeEnabled;
        _controller.UpdateProfile(prof);
        ScheduleSave();
    }

    private void RandomizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
            return;

        ClickerProfile prof = ActiveProfile;
        prof.RandomizePercent = (int)Math.Round(e.NewValue);
        RandomizeText.Text = $"±{prof.RandomizePercent} %";
        _controller.UpdateProfile(prof);
        ScheduleSave();
    }

    // ---------------------------------------------------------------------------
    // Klick-Karte
    // ---------------------------------------------------------------------------

    private void TypeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        ActiveProfile.ClickType = TypeDoubleRadio.IsChecked == true ? ClickType.Double : ClickType.Single;
        _controller.UpdateProfile(ActiveProfile);
        ScheduleSave();
    }

    private void RepeatRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        ClickerProfile prof = ActiveProfile;
        prof.RepeatMode = RepeatCountRadio.IsChecked == true ? RepeatMode.Count : RepeatMode.Infinite;
        CountBox.IsEnabled = prof.RepeatMode == RepeatMode.Count;
        if (CountBox.IsEnabled)
            ValidateCountInput(); // aktuelle Eingabe gegenprüfen
        else
            SetInvalid(CountBox, CountError, null); // Hinweis verschwindet, wenn ausgegraut
        _controller.UpdateProfile(prof);
        ScheduleSave();
    }

    private void CountBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
            return;
        ValidateCountInput();
    }

    /// <summary>Klick-Anzahl prüfen und nur bei gültigem Wert übernehmen.</summary>
    private void ValidateCountInput()
    {
        bool ok = int.TryParse(CountBox.Text.Trim(), NumberStyles.Integer, De, out int count)
            && count is >= 1 and <= 1_000_000;
        SetInvalid(CountBox, CountError, ok ? null : "Ungültig – erlaubt sind 1 bis 1.000.000.");
        if (!ok)
            return;

        ActiveProfile.RepeatCount = count;
        _controller.UpdateProfile(ActiveProfile);
        ScheduleSave();
    }

    // ---------------------------------------------------------------------------
    // Positions-Karte
    // ---------------------------------------------------------------------------

    private void PositionRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        ActiveProfile.PositionMode = PosFixedRadio.IsChecked == true
            ? PositionMode.Fixed
            : PositionMode.Current;
        _controller.UpdateProfile(ActiveProfile);
        ScheduleSave();
    }

    private async void CapturePosButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        bool wasArmed = _controller.Armed;
        if (wasArmed)
            _controller.Armed = false;

        CapturePosButton.IsEnabled = false;
        CapturePosButton.Content = "Klicke irgendwo auf den Bildschirm … (Esc = Abbrechen)";
        try
        {
            (int X, int Y)? pos = await _controller.CapturePositionAsync();
            if (pos is not null)
            {
                ClickerProfile prof = ActiveProfile;
                prof.FixedX = pos.Value.X;
                prof.FixedY = pos.Value.Y;
                if (prof.PositionMode == PositionMode.Current)
                {
                    prof.PositionMode = PositionMode.Fixed; // Radio-Handler setzt denselben Wert
                    PosFixedRadio.IsChecked = true;
                }
                _controller.UpdateProfile(prof);
                UpdateFixedPosText();
                ScheduleSave();
            }
        }
        catch
        {
            // UI bereits beim Herunterfahren → Ergebnis verwerfen.
        }
        finally
        {
            try
            {
                CapturePosButton.Content = "Position festlegen";
                CapturePosButton.IsEnabled = true;
                if (wasArmed)
                    _controller.Armed = true;
            }
            catch
            {
                // dito
            }
        }
    }

    private void UpdateFixedPosText()
    {
        ClickerProfile prof = ActiveProfile;
        FixedPosText.Text = $"X: {prof.FixedX}, Y: {prof.FixedY}";
    }

    // ---------------------------------------------------------------------------
    // Not-Aus & Fenster
    // ---------------------------------------------------------------------------

    private async void StopKeyButton_Click(object sender, RoutedEventArgs e) => await RunKeyCaptureAsync(
        StopKeyButton,
        current: () => _settings.EmergencyStopKey,
        validate: key => key == ActiveProfile.Trigger
            ? "Die Not-Aus-Taste darf nicht der Auslöser sein. Bitte eine andere Taste wählen."
            : null,
        accept: key =>
        {
            _settings.EmergencyStopKey = key;
            _controller.EmergencyStopKey = key;
            EmergencyKeyText.Text = "Not-Aus: " + key.DisplayName;
            ScheduleSave();
        });

    private void TopmostCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _settings.AlwaysOnTop = TopmostCheck.IsChecked == true;
        Topmost = _settings.AlwaysOnTop;
        ScheduleSave();
    }

    // ---------------------------------------------------------------------------
    // Speichern
    // ---------------------------------------------------------------------------

    /// <summary>Änderung vormerken: Speichern läuft gebündelt 500 ms nach der letzten Änderung.</summary>
    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Sofort speichern; ein Fehler wird nur angezeigt, die App läuft weiter.</summary>
    private void SaveNow()
    {
        try
        {
            SettingsStore.Save(_settings);
            SaveErrorText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            SaveErrorText.Text = "Speichern fehlgeschlagen: " + ex.Message;
            SaveErrorText.Visibility = Visibility.Visible;
        }
    }

    // ---------------------------------------------------------------------------
    // Kleinkram
    // ---------------------------------------------------------------------------

    /// <summary>Rahmen + Hinweistext eines Eingabefelds auf gültig (null) oder ungültig (Meldung) setzen.</summary>
    private void SetInvalid(TextBox box, TextBlock hint, string? error)
    {
        if (error is null)
        {
            box.ClearValue(Control.BorderBrushProperty);   // zurück auf den Vorgabe-Style
            box.ClearValue(Control.BorderThicknessProperty);
            hint.Visibility = Visibility.Collapsed;
        }
        else
        {
            box.BorderBrush = ThemeBrush("DangerBrush");
            box.BorderThickness = new Thickness(2);
            hint.Text = error;
            hint.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Versionsnummer der eigenen Assembly, im Fehlerfall "1.0".</summary>
    private static string ReadVersionString()
    {
        try
        {
            return Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "1.0";
        }
        catch
        {
            return "1.0";
        }
    }
}
