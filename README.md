# DuctTagger

Плагин для Revit, автоматизирующий тегирование воздуховодов.

## Требования
- Revit 2025
- .NET 8.0

## Установка

Используйте установщик из папки `Installer/`.

## Структура проекта

- `DuctTagger.cs` - основной класс плагина
- `DuctTaggerApplication.cs` - класс приложения
- `Assets/` - ресурсы плагина
- `Installer/` - скрипты для создания установщика

## Сборка

```
dotnet build
```

## Создание установщика

```
powershell -ExecutionPolicy Bypass -File Installer/BuildInstaller.ps1
```
