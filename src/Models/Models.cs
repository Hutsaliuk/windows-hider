using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.Serialization;
using System.Text;
using System.Windows.Input;
using WindowsHider.Native;

namespace WindowsHider.Models
{
    public class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }

    public class RelayCommand : ICommand
    {
        private readonly Action<object> _execute;
        private readonly Predicate<object> _canExecute;

        public RelayCommand(Action<object> execute)
            : this(execute, null)
        {
        }

        public RelayCommand(Action<object> execute, Predicate<object> canExecute)
        {
            if (execute == null)
            {
                throw new ArgumentNullException("execute");
            }
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter)
        {
            return _canExecute == null || _canExecute(parameter);
        }

        public void Execute(object parameter)
        {
            _execute(parameter);
        }

        public void RaiseCanExecuteChanged()
        {
            EventHandler handler = CanExecuteChanged;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }
    }

    [DataContract]
    public class HotkeyConfig
    {
        [DataMember]
        public uint Modifiers { get; set; }

        [DataMember]
        public uint VirtualKey { get; set; }

        public HotkeyConfig()
        {
        }

        public HotkeyConfig(uint modifiers, uint virtualKey)
        {
            Modifiers = modifiers;
            VirtualKey = virtualKey;
        }

        public HotkeyConfig Clone()
        {
            return new HotkeyConfig(Modifiers, VirtualKey);
        }

        public bool EqualsBinding(HotkeyConfig other)
        {
            if (other == null)
            {
                return false;
            }
            return Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;
        }

        public string FormatDisplayString()
        {
            StringBuilder sb = new StringBuilder();
            if ((Modifiers & NativeMethods.MOD_CONTROL) != 0)
            {
                sb.Append("Ctrl + ");
            }
            if ((Modifiers & NativeMethods.MOD_SHIFT) != 0)
            {
                sb.Append("Shift + ");
            }
            if ((Modifiers & NativeMethods.MOD_ALT) != 0)
            {
                sb.Append("Alt + ");
            }
            if ((Modifiers & NativeMethods.MOD_WIN) != 0)
            {
                sb.Append("Win + ");
            }

            sb.Append(FormatVirtualKey((int)VirtualKey));
            return sb.ToString();
        }

        public static string FormatVirtualKey(int vk)
        {
            if (vk >= 0x30 && vk <= 0x39)
            {
                return ((char)vk).ToString();
            }
            if (vk >= 0x41 && vk <= 0x5A)
            {
                return ((char)vk).ToString();
            }

            Key wpfKey = KeyInterop.KeyFromVirtualKey(vk);
            switch (wpfKey)
            {
                case Key.OemTilde: return "~";
                case Key.OemMinus: return "-";
                case Key.OemPlus: return "=";
                case Key.OemOpenBrackets: return "[";
                case Key.OemCloseBrackets: return "]";
                case Key.OemPipe: return "\\";
                case Key.OemSemicolon: return ";";
                case Key.OemQuotes: return "'";
                case Key.OemComma: return ",";
                case Key.OemPeriod: return ".";
                case Key.OemQuestion: return "/";
                case Key.Space: return "Space";
                default: return wpfKey.ToString();
            }
        }
    }

    [DataContract]
    public class SavedProgramEntry
    {
        [DataMember]
        public string ExePath { get; set; }

        [DataMember]
        public string ExeName { get; set; }

        [DataMember]
        public string DisplayName { get; set; }

        public SavedProgramEntry()
        {
            ExePath = string.Empty;
            ExeName = string.Empty;
            DisplayName = string.Empty;
        }
    }

    [DataContract]
    public class AppConfig
    {
        [DataMember]
        public string Language { get; set; }

        [DataMember]
        public string Theme { get; set; }

        [DataMember]
        public HotkeyConfig HideHotkey { get; set; }

        [DataMember]
        public HotkeyConfig ShowHotkey { get; set; }

        [DataMember]
        public HotkeyConfig CloseHotkey { get; set; }

        [DataMember]
        public bool HideSelfWindow { get; set; }

        [DataMember]
        public bool CloseSelfWindow { get; set; }

        [DataMember]
        public bool MuteHiddenApps { get; set; }

        [DataMember]
        public bool RunAsAdmin { get; set; }

        [DataMember]
        public List<SavedProgramEntry> MarkedPrograms { get; set; }

        public AppConfig()
        {
            ApplyDefaults();
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            ApplyDefaults();
        }

        private void ApplyDefaults()
        {
            Language = "en";
            Theme = "system";
            HideHotkey = new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x43); // Shift + Alt + C
            ShowHotkey = new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x56); // Shift + Alt + V
            CloseHotkey = new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x58); // Shift + Alt + X
            HideSelfWindow = true;
            CloseSelfWindow = true;
            MuteHiddenApps = true;
            RunAsAdmin = false;
            MarkedPrograms = new List<SavedProgramEntry>();
        }

        public static AppConfig CreateDefault()
        {
            return new AppConfig();
        }
    }
}
