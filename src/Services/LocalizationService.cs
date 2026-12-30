using System;
using System.Collections.Generic;
using WindowsHider.Models;

namespace WindowsHider.Services
{
    public class LocalizationService : ObservableObject
    {
        private readonly Dictionary<string, string> _en;
        private readonly Dictionary<string, string> _uk;
        private string _currentLanguage;

        public LocalizationService(string initialLanguage)
        {
            _en = BuildEnglish();
            _uk = BuildUkrainian();
            _currentLanguage = NormalizeLanguage(initialLanguage);
        }

        public string CurrentLanguage
        {
            get { return _currentLanguage; }
            set
            {
                string normalized = NormalizeLanguage(value);
                if (_currentLanguage != normalized)
                {
                    _currentLanguage = normalized;
                    OnPropertyChanged("CurrentLanguage");
                    OnPropertyChanged("Item[]");
                }
            }
        }

        public string this[string key]
        {
            get
            {
                Dictionary<string, string> dict = (_currentLanguage == "uk") ? _uk : _en;
                string value;
                if (dict.TryGetValue(key, out value))
                {
                    return value;
                }
                if (_en.TryGetValue(key, out value))
                {
                    return value;
                }
                return key;
            }
        }

        public string Format(string key, params object[] args)
        {
            string pattern = this[key];
            return string.Format(pattern, args);
        }

        public static string NormalizeLanguage(string language)
        {
            if (!string.IsNullOrEmpty(language) &&
                string.Equals(language.Trim(), "uk", StringComparison.OrdinalIgnoreCase))
            {
                return "uk";
            }
            return "en";
        }

        public Dictionary<string, string> GetTable(string language)
        {
            return (NormalizeLanguage(language) == "uk") ? _uk : _en;
        }

        private static Dictionary<string, string> BuildEnglish()
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            d["AppTitle"] = "Windows Hider";
            d["AppSubtitle"] = "Instantly hide selected apps & fullscreen games";
            d["LanguageLabel"] = "Language:";
            d["ThemeLabel"] = "Theme:";
            d["ThemeSystem"] = "System";
            d["ThemeLight"] = "Light";
            d["ThemeDark"] = "Dark";
            d["HiddenCountBadge"] = "Hidden windows: {0}";

            d["AdminActiveText"] = "Running as Administrator (full compatibility with elevated games)";
            d["AdminStandardText"] = "Standard permissions (some elevated games may block global hotkeys)";
            d["RestartAsAdminBtn"] = "Restart as Administrator";
            d["ElevationErrorTitle"] = "Elevation Failed";
            d["ElevationErrorMessage"] = "Could not restart with Administrator privileges: {0}";

            d["HideCardTitle"] = "Hide Selected Programs";
            d["HideCardDescription"] = "Press this shortcut to completely hide all apps marked \"Hide\" from the screen, taskbar, Alt+Tab, and Win+Tab:";
            d["ShowCardTitle"] = "Show Hidden Programs";
            d["ShowCardDescription"] = "Press this shortcut to restore all hidden windows and their audio:";
            d["CloseCardTitle"] = "Close Hidden Programs";
            d["CloseCardDescription"] = "Press this shortcut to silently close all hidden programs without showing them on screen:";
            d["ChangeBtn"] = "Change";
            d["HideNowBtn"] = "Hide Now";
            d["ShowAllNowBtn"] = "Show All Now";
            d["CloseHiddenNowBtn"] = "Close Hidden";

            d["OptionsSectionTitle"] = "Behavior Options";
            d["HideSelfToggle"] = "Also hide this Windows Hider window";
            d["HideSelfHint"] = "Hides this window with no tray icon (relaunch the .exe anytime to reopen settings)";
            d["CloseSelfToggle"] = "Also close this Windows Hider window after closing hidden programs";
            d["CloseSelfHint"] = "Exits Windows Hider once all hidden programs are closed (if off, keeps current window state)";
            d["MuteAudioToggle"] = "Mute audio of hidden programs";
            d["MuteAudioHint"] = "Mutes sound of hidden apps & games and restores it when shown again";
            d["RunAsAdminToggle"] = "Always run as Administrator on startup";
            d["RunAsAdminHint"] = "Recommended so global hotkeys work inside fullscreen games running as Administrator";

            d["ProgramsSectionTitle"] = "Programs List";
            d["ProgramsSectionHint"] = "Choose \"Hide\" for programs that should disappear on the hide shortcut. Saved automatically between sessions.";
            d["RefreshBtn"] = "Refresh";
            d["EmptyProgramsText"] = "No open user windows or saved programs found.";

            d["ActionHide"] = "Hide";
            d["ActionDoNotHide"] = "Do not hide";

            d["StatusOpenOne"] = "Open (1 window)";
            d["StatusOpenMany"] = "Open ({0} windows)";
            d["StatusHidden"] = "Hidden";
            d["StatusNotRunning"] = "Not running (saved)";

            d["HotkeyDialogTitleHide"] = "Change Hide Shortcut";
            d["HotkeyDialogTitleShow"] = "Change Show Shortcut";
            d["HotkeyDialogTitleClose"] = "Change Close Hidden Shortcut";
            d["HotkeyDialogPrompt"] = "Press your desired key combination (must include Ctrl, Shift, Alt, or Win + a key):";
            d["HotkeyDialogWaiting"] = "Waiting for key combination...";
            d["HotkeyDialogCurrent"] = "Current: {0}";
            d["HotkeySaveBtn"] = "Save";
            d["HotkeyCancelBtn"] = "Cancel";
            d["HotkeyErrorModifier"] = "Include at least one modifier key (Ctrl, Shift, Alt, or Win) together with a regular key.";
            d["HotkeyErrorDuplicate"] = "Shortcuts cannot be identical. Please choose a different combination.";
            d["HotkeyErrorRegister"] = "Windows could not register this shortcut (it may already be in use by another program).";
            d["HotkeyRegistrationWarningTitle"] = "Hotkey Warning";
            d["HotkeyRegistrationWarningBody"] = "Could not register one or more global hotkeys ({0}). Another program may be using the same combination. You can change the shortcut in the app.";
            return d;
        }

        private static Dictionary<string, string> BuildUkrainian()
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            d["AppTitle"] = "Windows Hider";
            d["AppSubtitle"] = "Миттєве приховування вибраних програм та повноекранних ігор";
            d["LanguageLabel"] = "Мова:";
            d["ThemeLabel"] = "Тема:";
            d["ThemeSystem"] = "Як на пристрої";
            d["ThemeLight"] = "Світла";
            d["ThemeDark"] = "Темна";
            d["HiddenCountBadge"] = "Приховано вікон: {0}";

            d["AdminActiveText"] = "Працює з правами Адміністратора (повна сумісність з іграми)";
            d["AdminStandardText"] = "Звичайні права (ігри з правами Адміна можуть блокувати гарячі клавіші)";
            d["RestartAsAdminBtn"] = "Перезапустити як Адміністратор";
            d["ElevationErrorTitle"] = "Помилка підвищення прав";
            d["ElevationErrorMessage"] = "Не вдалося перезапустити з правами Адміністратора: {0}";

            d["HideCardTitle"] = "Приховати вибрані програми";
            d["HideCardDescription"] = "Натисніть цю комбінацію, щоб повністю приховати всі програми зі статусом «Приховувати» з екрана, панелі завдань, Alt+Tab та Win+Tab:";
            d["ShowCardTitle"] = "Показати приховані програми";
            d["ShowCardDescription"] = "Натисніть цю комбінацію, щоб повернути всі приховані вікна та їхній звук:";
            d["CloseCardTitle"] = "Закрити приховані програми";
            d["CloseCardDescription"] = "Натисніть цю комбінацію, щоб тихо закрити всі приховані програми без їх появи на екрані:";
            d["ChangeBtn"] = "Змінити";
            d["HideNowBtn"] = "Приховати зараз";
            d["ShowAllNowBtn"] = "Показати всі";
            d["CloseHiddenNowBtn"] = "Закрити приховані";

            d["OptionsSectionTitle"] = "Налаштування поведінки";
            d["HideSelfToggle"] = "Ховати також вікно цієї програми";
            d["HideSelfHint"] = "Ховає це вікно без іконки в треї (повторний запуск .exe знову відкриє налаштування)";
            d["CloseSelfToggle"] = "Закривати також вікно цієї програми після закриття прихованих";
            d["CloseSelfHint"] = "Завершує роботу Windows Hider після закриття всіх прихованих програм (якщо вимкнено — зберігає поточний стан вікна)";
            d["MuteAudioToggle"] = "Вимикати звук прихованих програм";
            d["MuteAudioHint"] = "Глушить звук прихованих програм та ігор і повертає його при відновленні";
            d["RunAsAdminToggle"] = "Завжди запускати з правами Адміністратора";
            d["RunAsAdminHint"] = "Рекомендовано, щоб гарячі клавіші працювали в повноекранних іграх";

            d["ProgramsSectionTitle"] = "Список програм";
            d["ProgramsSectionHint"] = "Виберіть «Приховувати» для програм, які повинні зникати при натисканні комбінації. Вибір зберігається між сесіями.";
            d["RefreshBtn"] = "Оновити";
            d["EmptyProgramsText"] = "Відкритих програм або збережених записів не знайдено.";

            d["ActionHide"] = "Приховувати";
            d["ActionDoNotHide"] = "Не приховувати";

            d["StatusOpenOne"] = "Відкрито (1 вікно)";
            d["StatusOpenMany"] = "Відкрито (вікон: {0})";
            d["StatusHidden"] = "Приховано";
            d["StatusNotRunning"] = "Не запущено (збережено)";

            d["HotkeyDialogTitleHide"] = "Зміна комбінації приховування";
            d["HotkeyDialogTitleShow"] = "Зміна комбінації показу";
            d["HotkeyDialogTitleClose"] = "Зміна комбінації закриття прихованих";
            d["HotkeyDialogPrompt"] = "Натисніть бажану комбінацію клавіш (Ctrl, Shift, Alt або Win + клавіша):";
            d["HotkeyDialogWaiting"] = "Очікування комбінації клавіш...";
            d["HotkeyDialogCurrent"] = "Поточна: {0}";
            d["HotkeySaveBtn"] = "Зберегти";
            d["HotkeyCancelBtn"] = "Скасувати";
            d["HotkeyErrorModifier"] = "Додайте хоча б одну клавішу-модифікатор (Ctrl, Shift, Alt або Win) разом зі звичайною клавішею.";
            d["HotkeyErrorDuplicate"] = "Комбінації гарячих клавіш не можуть збігатися. Оберіть іншу комбінацію.";
            d["HotkeyErrorRegister"] = "Windows не може зареєструвати цю комбінацію (можливо, вона зайнята іншою програмою).";
            d["HotkeyRegistrationWarningTitle"] = "Попередження гарячих клавіш";
            d["HotkeyRegistrationWarningBody"] = "Не вдалося зареєструвати одну або кілька глобальних комбінацій ({0}). Можливо, їх вже використовує інша програма. Ви можете змінити комбінацію у вікні налаштувань.";
            return d;
        }
    }
}
