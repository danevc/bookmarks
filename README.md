# Bookmarks

## Русский

Bookmarks — менеджер закладок для Windows, который живёт в системном трее. Нажмите **Ctrl+Alt+D** в любом приложении, чтобы открыть поиск. Если сочетание уже занято, нажмите значок Bookmarks в трее.

В отличие от закладок в браузере, поиск доступен и во время работы в других программах. Он учитывает русскую и английскую раскладки: например, запрос `пше` найдёт `git`. Искать можно по названию, описанию и псевдонимам. Псевдоним папки помогает найти и вложенные записи. Для секретов предусмотрена блокировка при блокировке Windows и переходе в спящий режим.

**Запуск на Windows x64.** Скачайте [Bookmarks.exe из последнего выпуска](https://github.com/danevc/bookmarks/releases/latest/download/Bookmarks.exe) и запустите его. Среда .NET входит в сборку.

## English

Bookmarks is a Windows bookmark manager that runs in the system tray. Press **Ctrl+Alt+D** from any app to open search, or click the tray icon if another app uses the shortcut.

Unlike a browser bookmark menu, Bookmarks is available while you work in other applications. Search matches titles, descriptions and aliases, including aliases inherited from parent folders. It also checks both English and Russian keyboard layouts, so typing `пше` still finds `git`. The app locks secrets when Windows locks or goes to sleep.

**Run on Windows x64.** Download [Bookmarks.exe from the latest release](https://github.com/danevc/bookmarks/releases/latest/download/Bookmarks.exe) and run it. The executable includes the .NET runtime.

## Сборка / Build

Windows, .NET 8 SDK or later:

```powershell
dotnet publish Bookmarks.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/publish
```
