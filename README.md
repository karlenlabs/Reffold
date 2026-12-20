<p align="center">
  <img src="assets/readme/reffold-demo.gif" alt="Скриншот вставляется в карман на панели задач по Ctrl+V" width="760">
</p>

<h1 align="center">Reffold</h1>

<p align="center">
  <b>Карман для референсов прямо на панели задач Windows.</b><br>
  Увидел красивый экран → снял скриншот → навёл на карман и нажал <kbd>Ctrl</kbd>+<kbd>V</kbd>. Всё.
</p>

<p align="center">
  <a href="https://github.com/karlenlabs/Reffold/releases/latest"><img src="https://img.shields.io/github/v/release/karlenlabs/Reffold?label=%D0%B2%D0%B5%D1%80%D1%81%D0%B8%D1%8F&color=7c48e0" alt="Версия"></a>
  <a href="https://github.com/karlenlabs/Reffold/releases"><img src="https://img.shields.io/github/downloads/karlenlabs/Reffold/total?label=%D1%81%D0%BA%D0%B0%D1%87%D0%B8%D0%B2%D0%B0%D0%BD%D0%B8%D1%8F&color=36b37e" alt="Скачивания"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4?logo=windows" alt="Windows 10 и 11">
  <img src="https://img.shields.io/badge/.NET-10-512bd4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/%D0%BB%D0%B8%D1%86%D0%B5%D0%BD%D0%B7%D0%B8%D1%8F-MIT-lightgrey" alt="MIT"></a>
</p>

<p align="center">
  <a href="https://github.com/karlenlabs/Reffold/releases/latest/download/Reffold.exe"><b>⬇ Скачать Reffold для Windows</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/karlenlabs/Reffold/releases/latest">Установщик и ZIP</a>
  &nbsp;·&nbsp;
  <a href="docs/MANUAL.md">Полное руководство</a>
</p>

---

## Зачем

Раньше референсы расползались: часть в Figma (а потом забываешь, в каком файле), часть в закладках браузера, часть в «Сохранённых». Reffold — одно место, куда кадр попадает за секунду и откуда его потом легко достать.

Без отдельного окна, без аккаунта и без облака. Всё хранится на твоём компьютере.

## Как это работает

| | |
|---|---|
| **1. Сними** | Любым способом: <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>S</kbd>, PrintScreen, «Копировать изображение» в браузере. |
| **2. Положи** | Наведи курсор на карман на панели задач и нажми <kbd>Ctrl</kbd>+<kbd>V</kbd>. Или перетащи файлы прямо на значок. |
| **3. Найди** | Клик по карману открывает галерею. Ищи по словам с картинки, тегам, цвету или похожести. |

При наведении на карман всплывает лента с последними кадрами. Клик по кадру в ленте копирует его обратно в буфер, чтобы сразу вставить в Figma или в чат.

## Как это выглядит

<p align="center">
  <img src="docs/screens/1.3/gallery-Aurora.png" alt="Галерея Reffold в скине Aurora" width="860">
</p>

<table>
  <tr>
    <td><img src="docs/screens/1.3/gallery-Pocket.png" alt="Скин Pocket"></td>
    <td><img src="docs/screens/1.3/gallery-Graphite.png" alt="Скин Graphite"></td>
    <td><img src="docs/screens/1.3/gallery-Frost.png" alt="Скин Frost"></td>
  </tr>
  <tr>
    <td align="center"><sub>Pocket</sub></td>
    <td align="center"><sub>Graphite</sub></td>
    <td align="center"><sub>Frost</sub></td>
  </tr>
</table>

<p align="center">
  <img src="docs/screens/1.3/viewer-Aurora.png" alt="Просмотр кадра с палитрой, тегами и подборками" width="860">
</p>

## Возможности

**Сохранение без лишних движений**
- Вставка по <kbd>Ctrl</kbd>+<kbd>V</kbd> над значком, перетаскивание файлов на значок или в галерею, импорт PNG, JPEG, BMP, GIF и TIFF.
- Лента последних кадров при наведении, клик копирует кадр обратно.
- Повторная вставка того же изображения не создаёт дубль.

**Поиск, который помнит за тебя**
- Текст с картинки распознаётся локально (Windows OCR) и участвует в поиске.
- Категории определяются автоматически, но их можно поправить вручную.
- Поиск по цвету и кнопка «Найти похожие».

**Порядок**
- Подборки: свои коллекции под проект, например «Онбординг банка». Кадр можно добавить в несколько.
- Теги-чипы, заметка и ссылка на источник у каждого кадра.
- Избранное, выделение группой, корзина с восстановлением.

**Работа с кадром**
- Просмотр в оригинальном размере, масштаб до 800%.
- Пипетка (HEX, RGB, HSL) и палитра из шести оттенков с кодами.
- Копирование текста целиком или выделенной области.

**Внешний вид**
- Четыре скина: Pocket, Graphite, Frost, Aurora.
- Шесть вариантов значка на панели задач.
- Работает на всех мониторах с одной общей коллекцией.

**Надёжность**
- Атомарная запись и резервная копия описаний кадров.
- Экспорт и восстановление коллекции из ZIP.
- Журнал ошибок и перезапуск после сбоя.

## Как начать пользоваться

1. Скачай [Reffold.exe](https://github.com/karlenlabs/Reffold/releases/latest/download/Reffold.exe) и положи в постоянную папку. Установка не нужна. Если удобнее установщик, он есть на [странице выпуска](https://github.com/karlenlabs/Reffold/releases/latest).
2. Запусти файл. Справа на панели задач появится значок кармана.
3. Сделай скриншот, наведи курсор на значок и нажми <kbd>Ctrl</kbd>+<kbd>V</kbd>. Галочка на значке значит, что кадр сохранён.
4. Кликни по значку, чтобы открыть галерею. Правый клик открывает настройки, выбор скина и выход.

> Windows может показать предупреждение SmartScreen, потому что у файла нет цифровой подписи. Нажми «Подробнее» → «Выполнить в любом случае».

Коллекция хранится в `%LOCALAPPDATA%\ReferencePocket\Library` обычными PNG-файлами с описаниями в JSON рядом. Обновление и удаление описаны в [руководстве](docs/MANUAL.md#обновление-и-перенос).

## Что нового в 1.3

- **Подборки.** Собирай кадры под задачу и перетаскивай карточки прямо на подборку в списке слева.
- **Своя категория.** Клик по названию кадра меняет категорию или создаёт новую.
- **Понятные подписи.** На карточке теперь видно заметку, главные теги или источник, а не «Скриншот».
- **Теги-чипы** и коды цветов прямо на палитре.
- Кнопка настроек в галерее и много мелких правок интерфейса.

[Все изменения](https://github.com/karlenlabs/Reffold/releases)

<details>
<summary><b>Для разработчиков</b></summary>

<br>

WPF, .NET 10, Windows x64. Для сборки нужны PowerShell 7 и SDK .NET 10.0.405 или новее из линейки 10.0.4xx.

```powershell
# Собрать выпуск: EXE, ZIP и контрольные суммы
$stage = ./scripts/Build-Release.ps1

# Запустить тесты, например проверку раскладки галереи
dotnet run --project tests/ResponsiveLayout -c Release

# Снять скриншоты для README на демо-коллекции
dotnet run --project tests/Showcase -c Release
```

Проверки лежат в `tests/`: загрузка 10 000 кадров, восстановление повреждённой коллекции, совместимость старых версий, раскладка окон и другие. Подробности о сборке, установщике и отчётах по этапам есть в [руководстве](docs/MANUAL.md#сборка).

</details>

## Лицензия

[MIT](LICENSE) © 2026 Karlen Arutyunyan
