using System;
using System.Windows.Media;
using WindowsHider.Models;
using WindowsHider.Services;

namespace WindowsHider.ViewModels
{
    public class LanguageOptionItem
    {
        public string Code { get; set; }
        public string Name { get; set; }

        public LanguageOptionItem(string code, string name)
        {
            Code = code;
            Name = name;
        }

        public override string ToString()
        {
            return Name ?? string.Empty;
        }
    }

    public class ThemeOptionItem : ObservableObject
    {
        private readonly LocalizationService _loc;
        private readonly string _code;

        public ThemeOptionItem(LocalizationService loc, string code)
        {
            _loc = loc;
            _code = code;
        }

        public string Code
        {
            get { return _code; }
        }

        public string DisplayText
        {
            get
            {
                if (_code == ThemeService.ThemeLight) return _loc["ThemeLight"];
                if (_code == ThemeService.ThemeDark) return _loc["ThemeDark"];
                return _loc["ThemeSystem"];
            }
        }

        public void RefreshText()
        {
            OnPropertyChanged("DisplayText");
        }

        public override string ToString()
        {
            return DisplayText ?? string.Empty;
        }
    }

    public class HideOptionItem : ObservableObject
    {
        private readonly LocalizationService _loc;
        private readonly bool _shouldHide;

        public HideOptionItem(LocalizationService loc, bool shouldHide)
        {
            _loc = loc;
            _shouldHide = shouldHide;
        }

        public bool ShouldHide
        {
            get { return _shouldHide; }
        }

        public string DisplayText
        {
            get { return _shouldHide ? _loc["ActionHide"] : _loc["ActionDoNotHide"]; }
        }

        public void RefreshText()
        {
            OnPropertyChanged("DisplayText");
        }

        public override string ToString()
        {
            return DisplayText ?? string.Empty;
        }
    }

    public class ProgramItemViewModel : ObservableObject
    {
        private readonly LocalizationService _loc;
        private readonly Action<ProgramItemViewModel> _onMarkedChanged;

        private string _displayName;
        private string _exePath;
        private string _exeName;
        private ImageSource _icon;
        private bool _isRunning;
        private int _windowCount;
        private bool _isHiddenByUs;
        private bool _isMarkedForHide;

        public ProgramItemViewModel(
            LocalizationService loc,
            string programKey,
            Action<ProgramItemViewModel> onMarkedChanged)
        {
            _loc = loc;
            ProgramKey = programKey;
            _onMarkedChanged = onMarkedChanged;
        }

        public string ProgramKey { get; private set; }

        public string DisplayName
        {
            get { return _displayName; }
            set
            {
                if (_displayName != value)
                {
                    _displayName = value;
                    OnPropertyChanged("DisplayName");
                }
            }
        }

        public string ExePath
        {
            get { return _exePath; }
            set
            {
                if (_exePath != value)
                {
                    _exePath = value;
                    OnPropertyChanged("ExePath");
                }
            }
        }

        public string ExeName
        {
            get { return _exeName; }
            set
            {
                if (_exeName != value)
                {
                    _exeName = value;
                    OnPropertyChanged("ExeName");
                    OnPropertyChanged("SubtitleText");
                }
            }
        }

        public ImageSource Icon
        {
            get { return _icon; }
            set
            {
                if (_icon != value)
                {
                    _icon = value;
                    OnPropertyChanged("Icon");
                }
            }
        }

        public bool IsRunning
        {
            get { return _isRunning; }
            set
            {
                if (_isRunning != value)
                {
                    _isRunning = value;
                    OnPropertyChanged("IsRunning");
                    OnPropertyChanged("StatusText");
                    OnPropertyChanged("SubtitleText");
                    OnPropertyChanged("StatusKind");
                }
            }
        }

        public int WindowCount
        {
            get { return _windowCount; }
            set
            {
                if (_windowCount != value)
                {
                    _windowCount = value;
                    OnPropertyChanged("WindowCount");
                    OnPropertyChanged("StatusText");
                    OnPropertyChanged("SubtitleText");
                }
            }
        }

        public bool IsHiddenByUs
        {
            get { return _isHiddenByUs; }
            set
            {
                if (_isHiddenByUs != value)
                {
                    _isHiddenByUs = value;
                    OnPropertyChanged("IsHiddenByUs");
                    OnPropertyChanged("StatusText");
                    OnPropertyChanged("SubtitleText");
                    OnPropertyChanged("StatusKind");
                }
            }
        }

        public bool IsMarkedForHide
        {
            get { return _isMarkedForHide; }
            set
            {
                if (_isMarkedForHide != value)
                {
                    _isMarkedForHide = value;
                    OnPropertyChanged("IsMarkedForHide");
                    if (_onMarkedChanged != null)
                    {
                        _onMarkedChanged(this);
                    }
                }
            }
        }

        public void SetMarkedSilently(bool marked)
        {
            if (_isMarkedForHide != marked)
            {
                _isMarkedForHide = marked;
                OnPropertyChanged("IsMarkedForHide");
            }
        }

        public string StatusKind
        {
            get
            {
                if (_isHiddenByUs)
                {
                    return "Hidden";
                }
                if (_isRunning)
                {
                    return "Open";
                }
                return "Closed";
            }
        }

        public string StatusText
        {
            get
            {
                if (_isHiddenByUs)
                {
                    return _loc["StatusHidden"];
                }
                if (_isRunning)
                {
                    if (_windowCount <= 1)
                    {
                        return _loc["StatusOpenOne"];
                    }
                    return _loc.Format("StatusOpenMany", _windowCount);
                }
                return _loc["StatusNotRunning"];
            }
        }

        public string SubtitleText
        {
            get
            {
                if (string.IsNullOrEmpty(_exeName))
                {
                    return StatusText;
                }
                return string.Format("{0}  •  {1}", _exeName, StatusText);
            }
        }

        public void RefreshLocalization()
        {
            OnPropertyChanged("StatusText");
            OnPropertyChanged("SubtitleText");
        }
    }
}
