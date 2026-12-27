# Rennart TrackRoom

**Version 1.06** — локальный Windows-каталогизатор WAV/MP3/MIDI для архива сгенерированной музыки. Интерфейс приложения — английский. Аудиотеги, обложки, облачные сервисы и сетевые источники музыки не используются.

## Требования

- Windows 10/11 x64.
- Для сборки: **.NET 10 SDK**, доступный через `dotnet` в `PATH`.
- Для запуска опубликованной сборки: **.NET 10 Desktop Runtime** либо установленный .NET 10 SDK.
- Права на чтение музыки и на запись в папку каталога. Перемещение, переименование и удаление требуют соответствующих прав на файлы.

## Сборка

Дважды щёлкните `build.bat` в корне решения. Скрипт проверяет SDK, восстанавливает NuGet-пакеты, собирает Release, запускает тесты и публикует Windows x64 приложение.

Эквивалентные команды:

```bat
dotnet restore Rennart.TrackRoom.slnx
dotnet build Rennart.TrackRoom.slnx -c Release -m:1
dotnet test tests\Rennart.TrackRoom.Tests\Rennart.TrackRoom.Tests.csproj -c Release --no-build
```

Результат:

```text
artifacts\TrackRoom\
├─ Rennart.TrackRoom.exe          small launcher
└─ data\
   ├─ Rennart.TrackRoom.Desktop.exe
   ├─ application DLLs and resources
   ├─ fonts\                      bundled Roboto Condensed Light/Medium and optional user .ttf/.otf files
   └─ svg\                        32 Material Symbols SVG assets plus license/notice
```

Запускать нужно корневой `Rennart.TrackRoom.exe`. Он передаёт аргументы командной строки desktop-приложению и задаёт `data` рабочей папкой.

## Первый запуск и навигация

1. `File → New Catalog…` создаёт независимый `.rtrcat`.
2. **Add Folder to Catalog** подключает существующую физическую папку и рекурсивно сканирует WAV, MP3, MID и MIDI.
3. Новые файлы обнаруживаются только явным Rescan. Автоматическая проверка валидирует только уже известные записи.
4. В дереве остаются roots, папки с рекурсивным числом каталогизированных треков больше нуля и их предки. Счётчики включают Missing и не зависят от поиска/фильтров. Папки, созданные командой TrackRoom **New Folder…**, получают постоянный флаг `AlwaysVisible`: они видимы с нулём треков, сохраняются после Rescan и после повторного опустошения. Внешние пустые папки автоматически видимыми не становятся. **Remove from Catalog** удаляет запись и флаг, но не физическую папку.
5. **Collections** поддерживает вложенные группы и коллекции. Справа выводятся счётчики: для Collection — прямое число треков, для Group — уникальные треки всей ветви без повторов. Missing входит, поиск и фильтры не влияют. Auto Collections `Rating 5`, `Rejected` и `Previous Import` — одиночные системные представления со счётчиками.
6. Последний активный Folder, Collection или Collection Group сохраняется локально для каждого каталога, включая forced-visible пустую папку. При запуске восстанавливаются вкладка, раскрытые предки, выделение и прокрутка; multi-select сводится к последнему активному элементу. Auto Collections, выделенные треки, поиск и фильтры не восстанавливаются.
7. Folder context menu содержит **Open in Explorer** для одной доступной папки или root. **Find missing folder…** показывается только для одной Missing-папки. Правый клик сначала выбирает нужную папку.

Двойной клик запускает именно трек в строке, получившей жест. Выделение не меняет плеер, не раскрывает строку и не перестраивает её waveform. Строки имеют фиксированную высоту 42 и используют только coarse preview на 160 peaks.

## Previous Import

`Previous Import` всегда отображается первой в Collections и показывает новые catalog records последнего непустого import batch. Один Rescan Selected, Rescan All Roots или Add Folder to Catalog образует один batch независимо от числа папок. Пустой Rescan не создаёт batch и не стирает предыдущий импорт. Existing/Missing recovery, relink, rename, move и Copy не считаются новым импортом; повторный Rescan после Remove from Catalog создаёт новую запись и потому считается. Batch сохраняется в `.rtrcat` и восстанавливается после перезапуска. При отмене после частичного добавления фактически добавленные записи сохраняют свой batch. Старые каталоги не получают искусственно reconstructed history.

## Rating, Flags и сортировка

- Dropdown `≤`, `≥`, `=` задаёт сравнение рейтинга.
- Клик по SVG-звёздам 1–5 включает фильтр; повторный клик по выбранном значении снимает его. Подсвечиваются все звёзды от первой до выбранной: активные золотые, неактивные серые.
- Отдельной кнопки **Unrated** в панели фильтров нет.
- Outlined flag — Not Rejected, нейтральный в активном состоянии; filled flag — Rejected Only, красноватый.
- Оба флага неактивны для All; они взаимоисключающие, повторный клик возвращает All.
- Сортировка `File Name / Date Modified / Manual Order` остаётся dropdown; направление переключается `↑↓`.

В Inspector пять звёзд и два явных flag-действия находятся в одной строке; отдельного Toggle Rejected и **Play Selected** больше нет. Значки фильтров и Inspector центрированы и имеют фиксированный размер 16. В DataGrid Rating показывает соответствующее число золотых звёзд либо полностью пустую ячейку без рейтинга. Колонка **Status** показывает красноватый filled flag только для Rejected; Not Rejected остаётся полностью пустым. Прежняя текстовая Status-колонка удалена. Перед именем Missing-файла показывается `warning`, а имя сохраняет красноватую Missing-индикацию.

## Шрифты и темы

Скопируйте `.ttf` и `.otf` в `data\fonts`, затем откройте `Tools → Interface Font…` и нажмите **Reload Fonts**. Перезапуск не требуется.

- Семейство читается из внутренних metadata шрифта; несколько начертаний одного семейства группируются.
- Сохраняются Font Family и основной Font Size; размер применяется также к DataGrid и заголовкам колонок. Поле Main Font Size имеет увеличенную ширину.
- В архив включены `RobotoCondensed-Light.ttf` и `RobotoCondensed-Medium.ttf`. Основной шрифт по умолчанию — Roboto Condensed Light, размер 14. Надписи Folders, Collections и TRACK INSPECTOR используют Roboto Condensed Medium.
- Независимая настройка Icon Font Family и symbol-font fallback удалены. Interface icons — кэшированная vector geometry из 32 одноконтурных Material Symbols SVG в `data\svg`; variable fonts не используются.
- SVG paint `#E3E3E3` игнорируется, цвет задаёт Avalonia `Foreground`. Каждый SVG читается один раз, geometry разделяется всеми `PathIcon`; повреждённый или отсутствующий файл заменяется пустой geometry и не приводит к падению.
- Inline icons перед текстом имеют размер основного текста. Значки звёзд и флагов фильтров/Inspector остаются размером 16, а значки плеера имеют собственный фиксированный размер.
- Повреждённые или отсутствующие шрифты безопасно заменяются Inter; ошибки файлов показываются в диалоге.

Dark и Light themes используют нейтральные серые accents, фоны, панели, поля, кнопки, folder icons, waveform и player marker. Выбранная вкладка не имеет синего underline: фон `#292929` в Dark и светло-серый в Light. Семантические цвета сохранены: Rating — золотой, Rejected и Missing — красноватые, обычные значки — серые.

В DataGrid текущий трек плеера подсвечивается немного светлее фона (`#292929` в Dark), включая паузу; Stop снимает подсветку. Selection имеет приоритет и использует серый `#3a3a3a` вместо синего. Для Light предусмотрены соответствующие светло-серые состояния.

## Waveform и плеер

WAV/MP3 декодируются через NAudio. Stereo сводится в mono peak preview. По умолчанию используется абсолютная амплитуда; `Tools → Normalize Waveforms` включает нормализацию. Подробный player waveform на 800 peaks отделён от row previews на 160 peaks.

Отдельного seek Slider нет: клик и drag работают по всему полю player waveform, включая прозрачную область позади peaks. Круглый marker виден и в нулевой позиции. Во время drag визуальная позиция обновляется непрерывно, фактический NAudio seek выполняется при отпускании; pointer capture поддерживается.

Кнопки плеера квадратные, 60×60, с SVG Play/Pause, Stop и Sequential. Под ними находятся SVG Volume и слайдер громкости той же общей ширины. Время в формате `elapsed / total` использует Roboto Condensed Medium с размером основной Font Size +2, выровнено вправо непосредственно перед player waveform, по вертикальной оси waveform, с зазором 8 px. Sequential запускает последовательное проигрывание доступных треков текущего списка. Если список изменён, текущий трек завершается, после чего продолжение использует актуальный список; если текущий трек в нём отсутствует, последовательность начинается с первого доступного трека. Pause/Resume кнопкой и Space сохраняет режим. Двойной клик по другому треку больше не отключает Sequential — продолжение идёт от него. Explicit Stop и естественное завершение всего списка сохраняют прежнее поведение.

`Tools → Render Waveform Previews` обрабатывает Selected Tracks, Current View или Entire Catalog. Горизонтального zoom и loop нет.

## MIDI

MID/MIDI сканируются и используют общие Rating, Rejected, keywords, collections, Previous Import и physical operations. Воспроизведение выполняется через стандартный Windows MIDI output и NAudio. Play, Pause/Resume, Stop, double-click и Sequential работают; при Pause/Stop отправляется All Notes Off. Duration вычисляется по ticks и tempo map, поэтому `elapsed / total` сохраняется. Waveform и seek для MIDI не создаются, Bitrate и MP3 Text пустые, PCM Volume slider неактивен. Отсутствие Windows MIDI output приводит к понятному сообщению. Перед physical operations MIDI-устройство останавливается и освобождается.

## Track context commands

- **Go to folder** открывает Folders, раскрывает предков, выбирает только containing folder, очищает Collection selection, прокручивает дерево и по возможности сохраняет/показывает трек.
- **Show in Explorer** выделяет доступный файл. Для Missing открывается ближайшая существующая родительская папка; если её нет, выводится понятное сообщение.
- Контекстные команды привязаны к строке под правой кнопкой мыши.

Resize и reorder колонок сохраняются. Заголовки обрезаются с ellipsis, лишнее пространство не резервируется под выключенную сортировку. Track drag не запускается из headers; состояние drag сбрасывается после drop или release, но не при обычном промежуточном capture transition. Scrollbars не скрываются автоматически.

## Bitrate и ручной порядок

- Колонка **Bitrate** показывает PCM bitrate WAV и nominal bitrate CBR MP3 в `kbps`; VBR MP3 показывает duration-weighted average с префиксом `~`. Unknown/unreadable — пустая ячейка, не `0`.
- Missing сохраняет последнее известное значение. Rename/Move/Copy сохраняют technical metadata, Locate File перечитывает её. Каталоги schema v1 мигрируются до v2 без фонового сканирования: Bitrate появляется только после явного Rescan.
- Внутри DataGrid можно перетаскивать одну или несколько строк только при выборе ровно одной обычной Collection, **Manual Order**, пустом Search и отключенных Rating/Rejected filters. Порядок dragged rows сохраняется, insertion indicator показывает место вставки, selection сохраняется, один drop создаёт один Undo. Physical files не затрагиваются и подтверждение не требуется.
- Кнопки **Move Up / Move Down** сохранены. Drag навигационных Folder/Collection по-прежнему выполняет Move/Copy/Add, а не reorder.

## MP3 Text в Inspector

Для одного доступного MP3 read-only секция **MP3 Text** показывает Title (`TIT2`), Artist (`TPE1`), Album (`TALB`), Genre (`TCON`) и Comments (`COMM`). Поля можно выделять и копировать. Comments имеет многострочное поле 160–240 px с переносами и собственной прокруткой; Unicode и длинные prompts сохраняются полностью, несколько COMM разделяются пустой строкой. Чтение выполняется через TagLibSharp только по требованию с небольшим memory cache; save APIs не вызываются и аудиотеги не редактируются.

При Rating, Rejected, keywords, rename, файловых операциях, Undo/Redo, Rescan и фоновом обновлении Missing DataGrid не получает collection Reset: существующие row ViewModels обновляются и переупорядочиваются по ID, поэтому realized rows, current cell и logical viewport сохраняются. Selection обновляется только при фактическом изменении. При перестроении дерева промежуточные SelectionChanged от ListBox игнорируются, поэтому они не очищают DataGrid и не создают строки заново. Дополнительный видимый anchor используется при исчезновении или перемещении строк; если якорь исчез, выбирается ближайшая позиция. Счётчики navigation обновляются при каждом RefreshTracks без перестроения дерева. Явная смена навигации, поиска, фильтра или сортировки может позиционировать новое представление обычным образом.

## Каталог и sidecars

Для `Music.rtrcat` создаются:

- `Music.rtrcache\` — производные mono peak-данные waveform, не PCM.
- `Music.backups\` — до 10 автоматических backup-копий каталога.
- `Music.rtrcat.lock` — только пока каталог открыт; блокирует одновременную запись из второго экземпляра.

Изменения записываются сразу. При закрытии backup создаётся только после изменений. `File → Rename Catalog…` переименовывает `.rtrcat`, `.rtrcache` и `.backups` вместе. Настройки интерфейса и navigation history находятся в локальном `settings.json`, а не в `.rtrcat`.

## Missing и восстановление

- **Find missing folder…** работает для root и non-root папок.
- Допускается частичное восстановление: найденные записи становятся доступными, остальные сохраняются Missing.
- Track identity, rating, Rejected, keywords и collections сохраняются.
- При коллизии доступная запись сохраняется, keywords/collections объединяются, Rejected использует OR, а общий rating policy выбирается для batch.
- Вся операция имеет один session-Undo и не выполняет physical move, rename или overwrite.
- Вложенная папка, восстановленная вне исходного root, может стать новым catalog root.
- `Locate File` требует прежнее расширение и использует те же правила collision merge.
- FileSystemWatcher и lightweight fallback для временно недоступных roots автоматически обновляют Missing после возврата исходной папки. Selection, scroll и playback при этом не сбрасываются.

## Безопасность файлов

- **Remove from Catalog** не изменяет физические данные. Последующий Rescan создаёт новые записи без прежних пользовательских метаданных.
- **Move to Recycle Bin** использует Windows Recycle Bin и удаляет записи, keyword links и collection links. TrackRoom не восстанавливает такие файлы через Ctrl+Z.
- Move/Copy разрешены только в папки подключённых roots. Перезапись и автоматический `keep both` не выполняются; конфликты пропускаются и попадают в отчёт.
- Перед физической операцией с играющим файлом плеер останавливается и освобождает handle.
- Перед физическим удалением папки файловая система перепроверяется. Любой неучтённый объект, missing entry или расхождение блокирует удаление этой папки.
- Missing records можно оценивать, отклонять, размечать и организовывать. Их нельзя играть, переименовывать, перемещать, копировать или удалять физически.

## Основные клавиши и жесты

- `Ctrl+A` — выбрать текущий отфильтрованный список.
- `0…5` — снять рейтинг либо установить 1–5 для выделения.
- `X` — переключить Rejected для выделения.
- `Space` — Play/Pause/Resume, включая случай, когда фокус находится на кнопке фильтра; ввод пробелов в текстовых полях сохраняется.
- `Del` — действие по фокусу, всегда с подтверждением.
- `F2` — rename по фокусу.
- `Ctrl+Z` / `Ctrl+Y` — session Undo / Redo.
- Drag треков на папку — physical move после подтверждения; `Ctrl+drag` — copy. Navigation явно разрешает effects в DragOver, подсвечивает destination и определяет папку по фактической позиции pointer; drop в ту же папку является no-op.
- Drag треков на пользовательскую Collection — добавление ссылок без physical move. Source и targets используют Avalonia 12 in-process `DataFormat<Guid[]>` с фактическими dragged IDs; счётчик Collection обновляется сразу. Проигрываемый трек перед physical Move останавливается и освобождается, после чего перемещение выполняется.
- Drag строк внутри разрешённого Manual Order view — reorder с одним Undo и без physical operations.

## Проверка

24 интеграционных теста используют реальные временные SQLite-каталоги и файлы. Проверяются сканирование, recursive queries/counts, поиск, фильтры, keywords, коллекции, Undo/Redo, physical move/copy, missing/relink, partial folder recovery, batch collision merge, root promotion, повторное открытие, filesystem/catalog safety, waveform cache, schema v1→v2 migration, persistent empty-folder flags, bitrate preservation/relinking, Previous Import persistence, recursive collection counts, real Unicode/COMM reading и MIDI tempo-map duration.

Сборка Windows x64 и тесты проверены в sandbox. GUI, runtime fonts, NAudio playback, Explorer, Recycle Bin, filesystem watchers и launcher требуют финального smoke test на Windows. Используется `Microsoft.Data.Sqlite 10.0.15`; resolved native SQLite — 3.53.3.

## Структура решения

- `Rennart.TrackRoom.Core` — модели, запросы, поиск, платформенные интерфейсы и Undo.
- `Rennart.TrackRoom.Infrastructure` — SQLite, сканирование, коллекции, файлы, relink/merge и waveform cache.
- `Rennart.TrackRoom.Platform.Windows` — NAudio audio/MIDI playback, TagLibSharp read-only metadata и Windows file operations.
- `Rennart.TrackRoom.Desktop` — Avalonia UI, ViewModels, runtime fonts, watchers, диалоги и настройки.
- `Rennart.TrackRoom.Launcher` — небольшой корневой launcher.
- `Rennart.TrackRoom.Tests` — интеграционные тесты.
