using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WindowsHider.Models;
using WindowsHider.Native;
using WindowsHider.Services;

namespace WindowsHider.Views
{
    public class HotkeyCaptureDialog : Window
    {
        private readonly LocalizationService _loc;
        private readonly HotkeyConfig[] _otherBindings;
        private readonly Func<HotkeyConfig, bool> _applyHotkeyTest;

        private readonly TextBlock _previewText;
        private readonly TextBlock _errorText;
        private readonly Button _saveButton;

        private HotkeyConfig _capturedBinding;

        public HotkeyCaptureDialog(
            Window owner,
            LocalizationService loc,
            string dialogTitle,
            HotkeyConfig currentBinding,
            HotkeyConfig[] otherBindings,
            bool isDark,
            Func<HotkeyConfig, bool> applyHotkeyTest)
        {
            Owner = owner;
            _loc = loc;
            _otherBindings = otherBindings ?? new HotkeyConfig[0];
            _applyHotkeyTest = applyHotkeyTest;
            _capturedBinding = currentBinding != null ? currentBinding.Clone() : null;

            Title = dialogTitle;
            Width = 440;
            Height = 270;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");

            Color bg = isDark ? Color.FromRgb(17, 24, 39) : Color.FromRgb(243, 244, 246);
            Color boxBg = isDark ? Color.FromRgb(31, 41, 55) : Colors.White;
            Color promptFg = isDark ? Color.FromRgb(209, 213, 219) : Color.FromRgb(55, 65, 81);
            Color textFg = isDark ? Color.FromRgb(243, 244, 246) : Color.FromRgb(17, 24, 39);
            Color accent = isDark ? Color.FromRgb(59, 130, 246) : Color.FromRgb(37, 99, 235);
            Color cancelBg = isDark ? Color.FromRgb(39, 50, 66) : Colors.White;
            Color cancelBorder = isDark ? Color.FromRgb(75, 85, 99) : Color.FromRgb(209, 213, 219);
            Color errFg = isDark ? Color.FromRgb(252, 165, 165) : Color.FromRgb(220, 38, 38);

            Background = new SolidColorBrush(bg);

            SourceInitialized += delegate(object s, EventArgs e)
            {
                WindowInteropHelper helper = new WindowInteropHelper(this);
                ThemeService.ApplyWindowTitleBarDarkMode(helper.Handle, isDark);
            };

            Grid root = new Grid();
            root.Margin = new Thickness(20);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock prompt = new TextBlock();
            prompt.Text = _loc["HotkeyDialogPrompt"];
            prompt.TextWrapping = TextWrapping.Wrap;
            prompt.FontSize = 13;
            prompt.Foreground = new SolidColorBrush(promptFg);
            prompt.Margin = new Thickness(0, 0, 0, 14);
            Grid.SetRow(prompt, 0);
            root.Children.Add(prompt);

            Border box = new Border();
            box.Background = new SolidColorBrush(boxBg);
            box.BorderBrush = new SolidColorBrush(accent);
            box.BorderThickness = new Thickness(1.5);
            box.CornerRadius = new CornerRadius(8);
            box.Padding = new Thickness(14, 16, 14, 16);
            Grid.SetRow(box, 1);

            _previewText = new TextBlock();
            _previewText.Text = currentBinding != null
                ? _loc.Format("HotkeyDialogCurrent", currentBinding.FormatDisplayString())
                : _loc["HotkeyDialogWaiting"];
            _previewText.FontSize = 18;
            _previewText.FontWeight = FontWeights.SemiBold;
            _previewText.HorizontalAlignment = HorizontalAlignment.Center;
            _previewText.Foreground = new SolidColorBrush(textFg);
            box.Child = _previewText;
            root.Children.Add(box);

            _errorText = new TextBlock();
            _errorText.TextWrapping = TextWrapping.Wrap;
            _errorText.FontSize = 12;
            _errorText.Foreground = new SolidColorBrush(errFg);
            _errorText.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(_errorText, 2);
            root.Children.Add(_errorText);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(buttons, 3);

            Button cancelButton = new Button();
            cancelButton.Content = _loc["HotkeyCancelBtn"];
            cancelButton.Width = 96;
            cancelButton.Height = 32;
            cancelButton.Margin = new Thickness(0, 0, 8, 0);
            cancelButton.Background = new SolidColorBrush(cancelBg);
            cancelButton.Foreground = new SolidColorBrush(textFg);
            cancelButton.BorderBrush = new SolidColorBrush(cancelBorder);
            cancelButton.Click += delegate(object s, RoutedEventArgs e)
            {
                DialogResult = false;
                Close();
            };

            _saveButton = new Button();
            _saveButton.Content = _loc["HotkeySaveBtn"];
            _saveButton.Width = 96;
            _saveButton.Height = 32;
            _saveButton.Background = new SolidColorBrush(accent);
            _saveButton.Foreground = Brushes.White;
            _saveButton.BorderBrush = new SolidColorBrush(accent);
            _saveButton.FontWeight = FontWeights.SemiBold;
            _saveButton.IsEnabled = (_capturedBinding != null);
            _saveButton.Click += OnSaveClick;

            buttons.Children.Add(cancelButton);
            buttons.Children.Add(_saveButton);
            root.Children.Add(buttons);

            Content = root;
            PreviewKeyDown += OnDialogPreviewKeyDown;
        }

        public HotkeyConfig ResultBinding
        {
            get { return _capturedBinding; }
        }

        private void OnDialogPreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = (e.Key == Key.System) ? e.SystemKey : e.Key;

            if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                DialogResult = false;
                Close();
                return;
            }

            e.Handled = true;

            if (IsModifierKey(key))
            {
                return;
            }

            uint mods = 0;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= NativeMethods.MOD_CONTROL;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= NativeMethods.MOD_SHIFT;
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= NativeMethods.MOD_ALT;
            if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= NativeMethods.MOD_WIN;

            if (mods == 0)
            {
                _errorText.Text = _loc["HotkeyErrorModifier"];
                _saveButton.IsEnabled = false;
                return;
            }

            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk <= 0)
            {
                return;
            }

            HotkeyConfig candidate = new HotkeyConfig(mods, (uint)vk);
            _previewText.Text = candidate.FormatDisplayString();

            if (IsDuplicate(candidate))
            {
                _errorText.Text = _loc["HotkeyErrorDuplicate"];
                _saveButton.IsEnabled = false;
                return;
            }

            _capturedBinding = candidate;
            _errorText.Text = string.Empty;
            _saveButton.IsEnabled = true;
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_capturedBinding == null)
            {
                return;
            }

            if (IsDuplicate(_capturedBinding))
            {
                _errorText.Text = _loc["HotkeyErrorDuplicate"];
                return;
            }

            if (_applyHotkeyTest != null && !_applyHotkeyTest(_capturedBinding))
            {
                _errorText.Text = _loc["HotkeyErrorRegister"];
                return;
            }

            DialogResult = true;
            Close();
        }

        private bool IsDuplicate(HotkeyConfig candidate)
        {
            if (candidate == null || _otherBindings == null)
            {
                return false;
            }
            for (int i = 0; i < _otherBindings.Length; i++)
            {
                if (_otherBindings[i] != null && candidate.EqualsBinding(_otherBindings[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsModifierKey(Key key)
        {
            return key == Key.LeftCtrl || key == Key.RightCtrl ||
                   key == Key.LeftShift || key == Key.RightShift ||
                   key == Key.LeftAlt || key == Key.RightAlt ||
                   key == Key.LWin || key == Key.RWin;
        }
    }
}
