using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Reflection;
using KerkenezMental.UI.Localization;
using KerkenezMental.UI.Services;

namespace KerkenezMental.UI.Views;

public partial class MentalHealthView : UserControl
{
    private AppContextState? _context;
    private Func<bool>? _requestUnlock;
    private Func<Task<bool>>? _triggerEval;
    private Action<ReflectionProviderConfig?, bool>? _openReflectSheet;
    private bool _breathingActive;
    private readonly DispatcherTimer _whisperTimer;

    public MentalHealthView()
    {
        InitializeComponent();
        _whisperTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _whisperTimer.Tick += (_, _) =>
        {
            _whisperTimer.Stop();
            TxtSealedWhisper.Visibility = Visibility.Collapsed;
        };
    }

    public void Initialize(
        AppContextState context,
        Func<bool> requestUnlock,
        Func<Task<bool>> triggerEval,
        Action<ReflectionProviderConfig?, bool> openReflectSheet)
    {
        _context = context;
        _requestUnlock = requestUnlock;
        _triggerEval = triggerEval;
        _openReflectSheet = openReflectSheet;
        ApplyLocalization();
        Refresh();
    }

    public void ApplyLocalization()
    {
        TxtPrompt.Text = Strings.Get("Mental.Prompt");
        BtnSubmit.Content = Strings.Get("Mental.Submit");
        TxtHint.Text = Strings.Get("Mental.Hint");
        TxtReflectBtn.Text = Strings.Get("Reflect.Button");
        TxtRhythmTitle.Text = Strings.Get("Reflect.RhythmTitle");
        TxtRhythmEmpty.Text = Strings.Get("Reflect.RhythmEmpty");
        TxtTakeawayTitle.Text = Strings.Get("Reflect.TakeawayTitle");
        BtnUnlockWhisper.Content = Strings.Get("Mental.UnlockBtn");
    }

    public void Refresh()
    {
        if (_context is null)
            return;

        var counts = _context.Repository.GetCounts();
        if (counts.Failed > 0)
        {
            TxtQueueWhisper.Text = Strings.Format("Mental.QueueFailed", counts.Failed);
            BtnUnlockWhisper.Visibility = Visibility.Collapsed;
        }
        else if (counts.Pending > 0 && !_context.Session.IsUnlocked)
        {
            TxtQueueWhisper.Text = Strings.Format("Mental.UnlockToEval", counts.Pending);
            BtnUnlockWhisper.Visibility = Visibility.Visible;
        }
        else if (counts.Pending > 0)
        {
            TxtQueueWhisper.Text = Strings.Format("Mental.QueueCount", counts.Pending);
            BtnUnlockWhisper.Visibility = Visibility.Collapsed;
        }
        else
        {
            TxtQueueWhisper.Text = Strings.Get("Mental.QueueEmpty");
            BtnUnlockWhisper.Visibility = Visibility.Collapsed;
        }

        UpdateLastReflectionCaptionAndBreathing();
        UpdateContextualExtras();
    }

    public void SetEvaluationProgress(int done, int total)
    {
        TxtEvalProgress.Visibility = Visibility.Visible;
        TxtEvalProgress.Text = Strings.Format("Mental.Evaluating", done, total);
    }

    public void ClearEvaluationProgress()
    {
        TxtEvalProgress.Visibility = Visibility.Collapsed;
        TxtEvalProgress.Text = string.Empty;
    }

    private void UpdateLastReflectionCaptionAndBreathing()
    {
        if (_context is null)
            return;

        DateTimeOffset? last = _context.Config.LastEvaluatedUtc;
        bool overdue;
        if (last is null)
        {
            TxtLastReflection.Text = Strings.Get("Reflect.LastNever");
            overdue = _context.Repository.GetCounts().Total > 0;
        }
        else
        {
            int days = Math.Max(0, (int)Math.Floor((DateTimeOffset.UtcNow - last.Value).TotalDays));
            TxtLastReflection.Text = Strings.Format("Reflect.LastDays", days);
            overdue = days >= Math.Max(1, _context.Config.ReflectionIntervalDays);
        }

        SetBreathingPulse(overdue);
    }

    private void SetBreathingPulse(bool active)
    {
        if (_breathingActive == active)
            return;

        _breathingActive = active;
        if (active)
        {
            var anim = new DoubleAnimation(1.0, 0.72, (Duration)FindResource("MentalAnimBreathing"))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            BtnReflect.BeginAnimation(OpacityProperty, anim);
        }
        else
        {
            BtnReflect.BeginAnimation(OpacityProperty, null);
            BtnReflect.Opacity = 1.0;
        }
    }

    private void UpdateContextualExtras()
    {
        if (_context is null)
            return;

        RhythmCard.Visibility = _context.Config.ShowRhythmStrip ? Visibility.Visible : Visibility.Collapsed;
        TakeawayCard.Visibility = _context.Config.ShowLatestTakeaway ? Visibility.Visible : Visibility.Collapsed;

        if (_context.Config.ShowRhythmStrip)
        {
            RhythmDotsPanel.Children.Clear();
            if (!_context.Session.IsUnlocked)
            {
                TxtRhythmEmpty.Visibility = Visibility.Visible;
            }
            else
            {
                var start = DateTimeOffset.UtcNow.Date.AddDays(-29);
                var evals = _context.Session.GetDecryptedEvaluations(start, DateTimeOffset.UtcNow.AddDays(1));
                if (evals.Count == 0)
                {
                    TxtRhythmEmpty.Visibility = Visibility.Visible;
                }
                else
                {
                    TxtRhythmEmpty.Visibility = Visibility.Collapsed;
                    var byDay = evals
                        .GroupBy(e => e.Payload.EntryCreatedUtc.ToLocalTime().Date)
                        .ToDictionary(g => g.Key, g => g.Average(x => x.Payload.EvalRecord.M - x.Payload.EvalRecord.T));

                    var calmBrush = (Brush)FindResource("MentalRhythmCalmBrush");
                    var neutralBrush = (Brush)FindResource("MentalRhythmNeutralBrush");
                    var tenseBrush = (Brush)FindResource("MentalRhythmTenseBrush");
                    var emptyBrush = (Brush)FindResource("MentalRhythmEmptyBrush");

                    for (int i = 0; i < 30; i++)
                    {
                        var day = DateTime.Today.AddDays(-(29 - i));
                        Brush fill = emptyBrush;
                        if (byDay.TryGetValue(day, out double score))
                            fill = score >= 1.5 ? calmBrush : (score <= -2.0 ? tenseBrush : neutralBrush);

                        RhythmDotsPanel.Children.Add(new Ellipse
                        {
                            Width = 10,
                            Height = 10,
                            Margin = new Thickness(0, 0, 5, 5),
                            Fill = fill
                        });
                    }
                }
            }
        }

        if (_context.Config.ShowLatestTakeaway)
        {
            string? takeaway = _context.Session.IsUnlocked
                ? _context.ReflectionService.GetLatestTakeaway(_context.Session)
                : null;
            if (!string.IsNullOrWhiteSpace(takeaway) && _context.Session.IsUnlocked)
            {
                takeaway = PersonHandleTranslator.TranslateHandlesToNames(
                    takeaway,
                    _context.Session.GetPeopleMap(),
                    showNames: true,
                    Strings.Get("Reflections.RemovedSuffix"));
            }
            TxtTakeawayBody.Text = string.IsNullOrWhiteSpace(takeaway)
                ? Strings.Get("Reflect.TakeawayEmpty")
                : takeaway;
            TxtTakeawayBody.Foreground = string.IsNullOrWhiteSpace(takeaway)
                ? (Brush)FindResource("MentalTextMutedBrush")
                : (Brush)FindResource("MentalTextPrimaryBrush");
        }
    }

    private void TxtEntry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (_context?.Config.SubmitWithCtrlEnter == true)
        {
            if (ctrl)
            {
                e.Handled = true;
                SubmitEntry();
            }
        }
        else if (!shift)
        {
            e.Handled = true;
            SubmitEntry();
        }
    }

    private void BtnSubmit_Click(object sender, RoutedEventArgs e) => SubmitEntry();

    private async void SubmitEntry()
    {
        if (_context is null)
            return;

        string text = TxtEntry.Text;
        if (string.IsNullOrWhiteSpace(text))
            return;

        // Write-only public-key Drop-Box sealing works even while locked in OpSec mode.
        byte[] pubKey = _context.Repository.GetPublicKey();
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        try
        {
            _context.Repository.AppendSealedEntry(pubKey, utf8, captureDurationMs: 0);
        }
        finally
        {
            Array.Clear(utf8, 0, utf8.Length);
        }

        TxtEntry.Clear();
        _context.TouchActivity();

        // Subtle dissolve feedback confirming absorption into the vault.
        var fade = new DoubleAnimation(0.55, 1.0, (Duration)FindResource("MentalAnimCalm"));
        CanvasCard.BeginAnimation(OpacityProperty, fade);

        TxtSealedWhisper.Text = Strings.Get("Mental.SealedFade");
        TxtSealedWhisper.Visibility = Visibility.Visible;
        _whisperTimer.Stop();
        _whisperTimer.Start();

        Refresh();

        // If the local Evaluation server is already warm, evaluate immediately.
        if (_context.Session.IsUnlocked && _context.EvaluationServer.IsRunning && _triggerEval is not null)
        {
            await _triggerEval();
        }
    }

    private void BtnReflect_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;

        ReflectMenuItems.Children.Clear();
        foreach (var provider in _context.Config.ReflectionProviders)
        {
            var captured = provider;
            var btn = new Button
            {
                Content = provider.Name,
                Style = (Style)FindResource("MentalNavButtonStyle"),
                Padding = new Thickness(12, 8, 12, 8)
            };
            btn.Click += (_, _) =>
            {
                ReflectPopup.IsOpen = false;
                _openReflectSheet?.Invoke(captured, false);
            };
            ReflectMenuItems.Children.Add(btn);
        }

        var exportBtn = new Button
        {
            Content = Strings.Get("Reflect.ExportOption"),
            Style = (Style)FindResource("MentalNavButtonStyle"),
            Padding = new Thickness(12, 8, 12, 8)
        };
        exportBtn.Click += (_, _) =>
        {
            ReflectPopup.IsOpen = false;
            _openReflectSheet?.Invoke(null, false);
        };
        ReflectMenuItems.Children.Add(exportBtn);

        ReflectPopup.IsOpen = true;
    }

    private async void BtnUnlockWhisper_Click(object sender, RoutedEventArgs e)
    {
        if (_requestUnlock?.Invoke() == true && _triggerEval is not null)
        {
            Refresh();
            await _triggerEval();
        }
    }
}
