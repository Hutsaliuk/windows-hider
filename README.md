# Windows Hider

A lightweight, native Windows 11 utility to instantly hide selected applications and fullscreen games using customizable global hotkeys.

[English](#english) | [Українська](#українська)

---

## English

![Windows Hider — English UI](assets/screenshot-en.jpg)

### Features
- **Complete Window Hiding**: Selected windows disappear from the screen, Taskbar, `Alt+Tab`, and `Win+Tab`, without creating system tray icons.
- **Fullscreen Game Support**: Two-stage minimize-then-hide flow safely exits exclusive/borderless fullscreen without leaving frozen frames.
- **Anti-Cheat Safe**: Uses only standard Windows window-management APIs (`ShowWindow`, `EnumWindows`, `PROCESS_QUERY_LIMITED_INFORMATION`) and Core Audio WASAPI — no memory reading or DLL injection.
- **Audio Auto-Mute**: Automatically mutes audio of hidden apps and games and restores it when shown again.
- **Persistent Selection**: Choose **Hide** / **Do not hide** from the dropdown next to each app. Marked apps remain remembered across restarts (even when closed) until you switch them back to **Do not hide**.
- **Two Customizable Hotkeys**:
  - **Hide**: `Shift + Alt + C` (default)
  - **Show**: `Shift + Alt + V` (default)
- **Stealth Self-Hide**: Optionally hides Windows Hider itself when hiding apps (relaunch `WindowsHider.exe` anytime to reopen settings).
- **Bilingual UI & Themes**: Switch seamlessly between **English** (default) and **Українська**, and choose **System** (default), **Light**, or **Dark** theme.
- **Administrator Mode**: Optional elevation for global hotkey compatibility inside games running as Administrator.

### Download & Run
1. Download `WindowsHider.exe` (or the `.zip` archive) from the **Releases** page.
2. Run `WindowsHider.exe` — no installation or extra runtime required on Windows 10/11.

### Build from Source
No Visual Studio or external SDK is required on Windows 10/11 — it builds directly with the built-in .NET Framework 4.8 compiler:
- Double-click `build.bat`, **or** run:
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\build.ps1 -Package
  ```
- Output executable: `bin\Release\WindowsHider.exe` (and `dist\` when `-Package` is used).

---

## Українська

![Windows Hider — Український інтерфейс](assets/screenshot-uk.jpg)

### Можливості
- **Повне приховування вікон**: вибрані вікна зникають з екрана, панелі завдань, меню `Alt+Tab` та `Win+Tab` і не створюють іконок у системному треї.
- **Підтримка повноекранних ігор**: двоетапне згортання та приховування коректно виводить DirectX/Vulkan ігри з повноекранного режиму.
- **Безпека для античітів**: без втручання в пам'ять процесів чи ін'єкцій DLL — лише стандартні системні виклики Windows.
- **Автовимкнення звуку**: вимикає звук прихованих програм/ігор та відновлює його при поверненні.
- **Збереження списку**: виберіть **Приховувати** / **Не приховувати** у випадаючому списку навпроти програми — вибір зберігається між запусками (навіть для закритих програм), доки ви не виберете **Не приховувати**.
- **Дві окремі комбінації клавіш** (налаштовуються в інтерфейсі):
  - **Приховати**: `Shift + Alt + C` (за замовчуванням)
  - **Показати**: `Shift + Alt + V` (за замовчуванням)
- **Приховування самої програми**: опція дозволяє ховати також і вікно `Windows Hider` без іконки в треї (повторний запуск `.exe` відкриє налаштування).
- **Мова та Тема**: перемикач **English** / **Українська** та вибір теми (**Як на пристрої**, **Світла**, **Темна**).

### Локальна збірка з вихідного коду
На Windows 10/11 не потрібно встановлювати Visual Studio або сторонні SDK:
```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Package
```
Готовий файл з'явиться в `bin\Release\WindowsHider.exe`.

---

## License / Ліцензія

Copyright (c) 2026 Hutsaliuk Valentyn. All rights reserved.

Free for personal, educational, and internal organizational use. Resale, modification, redistribution, and code reuse in other applications are prohibited without prior written permission. See [LICENSE](LICENSE) for full terms in English and Ukrainian.

Безкоштовно для особистого, навчального та внутрішнього використання в компаніях. Перепродаж, модифікація, поширення та використання коду в інших програмах без письмового дозволу заборонені. Повний текст умов наведено у файлі [LICENSE](LICENSE).
