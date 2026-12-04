# Сборка и проверка

## Окружение

Для сборки требуются Windows x64, Windows PowerShell 5.1 и .NET SDK из полосы `10.0.4xx`. Файл `global.json` задаёт `10.0.402` с `rollForward: "latestPatch"`. Выполните `dotnet --version` из корня исходников. Проекты не содержат прямых `PackageReference`; для self-contained публикации нужны пакеты среды выполнения .NET для `win-x64`, доступные локально или через NuGet. Для запуска готового EXE установка .NET SDK не требуется.

## Сборка продукта

Из корня дерева исходников выполните в PowerShell:

```powershell
.\src\app\Build.ps1
.\src\.work\build\AntigravityGeminiDns.exe --version | Out-Host
.\src\.work\build\AntigravityGeminiDns.exe --verify-scripts | Out-Host
```

Ожидаемый результат для 1.2.0 — строка `1.2.0` и `"Verified": true` в JSON. Конвейер `Out-Host` позволяет дождаться завершения GUI-процесса и получить его вывод. Скрипт публикует `Release`, `win-x64`, `PublishSingleFile=true`, `PublishTrimmed=false`, `PublishReadyToRun=false` и встраивает PowerShell-движок и каталог `profiles.json` в ресурсы сборки.

Для проверки воспроизводимости соберите две чистые копии одного снимка в разных путях с той же версией SDK и runtime packs и сравните `Get-FileHash -Algorithm SHA256` обоих EXE (`Build.ps1` задаёт `Deterministic=true` и `PathMap`). Метаданные ZIP (временные метки записей) могут различаться, но встроенный `AntigravityGeminiDns.exe` должен совпадать побайтово.

## Упаковка

```powershell
.\src\app\Package.ps1 -ExePath .\src\.work\build\AntigravityGeminiDns.exe -OutputDirectory .\dist
.\src\tools\package-source.ps1 -OutputPath .\dist\AntigravityGeminiDns-1.2.0-src.zip
```

## Проверки

- `src\tests\Build-Tests.ps1` собирает отдельный тестовый EXE (`-OutputDirectory` позволяет держать его отдельно от продукта). Публичный Release EXE возвращает код `3` на `--self-test` и `--broker-status`.
- `src\tools\test.ps1 -Mode FAST` и `src\tools\test.ps1 -Mode STANDARD` запускают офлайн-проверки (сборка, `--self-test`, `NO_TEST_STAND`, контракты, `Engine.ps1` под tripwire, UI smoke/DPI, offline E2E) в неадминистративном профиле.
- Полный `src\tools\verify.ps1` требует изолированного неадминистративного интерактивного профиля (`-Tag`, `-DisposableProfileSid`, `-OwnerProfileSid`) и отсутствия ветки `HKCU:\Software\AgDnsTest`. Прогон с `-NoBuild` или `-ExeOverride` даёт статус `TESTS_PASS_SOURCE_UNPROVEN`.
- Подключение с UAC, реальная смена маршрута, восстановление сетевого состояния и ручной переход с 1.1.0 проверяются отдельно по [сценарию полевой проверки](NETWORK_COMPATIBILITY_FIELD_TEST.md) с сетевым снимком до и после.
