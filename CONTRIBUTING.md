# Участие в разработке

Спасибо за интерес к FrenchmansVpn!

## Правила

1. Создайте fork и отдельную ветку под изменение.
2. Соблюдайте стиль решения:
   - MVVM (CommunityToolkit.Mvvm) и WPF-UI для интерфейса;
   - слои `Shared` / `Core` / `Service` / `UI`, IPC только через контракты `VpnClient.Shared`;
   - `Nullable` включён, предупреждения являются ошибками (`TreatWarningsAsErrors=true`);
   - локализацию RU/EN/FR/DE поддерживайте с одинаковым набором ключей в `LocalizationService`.
3. Не добавляйте в репозиторий:
   - пароли, токены, приватные ключи, рабочие конфигурации и журналы;
   - результаты сборки (`bin/`, `obj/`, `artifacts/`, `*.msi`, `*.wixpdb`, `*.log`, `*.db`);
   - локальные пути и машинно-зависимые настройки;
   - временные `NuGet.config` и изменённые RID-специфичные `packages.lock.json`.
4. Не ослабляйте проверки безопасности: ACL/SID для IPC, проверку SHA-256 ядра, DPAPI для секретов, очистку только собственных объектов WFP.
5. Для изменений в логике добавляйте или обновляйте тесты.

## Проверка перед отправкой

```powershell
dotnet restore VpnClient.sln --locked-mode
dotnet build VpnClient.sln -c Release --no-restore
dotnet test VpnClient.sln -c Release --no-build
dotnet format VpnClient.sln --verify-no-changes
```

Требования к сборке MSI описаны в [docs/BUILDING.md](docs/BUILDING.md).

## Сообщения об ошибках

Приложите версию Windows и приложения, ожидаемое и фактическое поведение, шаги воспроизведения и **очищенные** фрагменты журналов. Не публикуйте секреты и персональные данные. Об уязвимостях сообщайте по правилам [SECURITY.md](SECURITY.md).

## Лицензия вклада

Отправляя pull request, вы соглашаетесь, что ваш вклад распространяется по лицензии MIT (см. [LICENSE](LICENSE)).
