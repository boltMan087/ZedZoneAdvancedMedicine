# Advanced Medicine API

[Документация API](README.md#русский) · [English](guide.en.md) · [Справочник V1](reference.md)

Руководство для авторов BepInEx-плагинов. Контракт `AdvancedMedicine.Api.V1` сейчас имеет версию `preview.1`.

## Подключение

1. Установите сборку Advanced Medicine, которая поддерживает `preview.1`.
2. Добавьте ссылку на установленную `AdvancedMedicine.dll` в проект плагина. Укажите `Private="false"` (`Copy Local = False`), чтобы использовать DLL установленного мода.
3. Объявите зависимость BepInEx от `advancedmedicine`. Для обязательной интеграции используйте `[BepInDependency("advancedmedicine", BepInDependency.DependencyFlags.HardDependency)]` на классе плагина.
4. Открывайте медицинский мир после загрузки сохранения или подключения к игре. Если интеграция факультативная, проверяйте наличие провайдера и маркер сборки `AdvancedMedicine.Api.V1 = preview.1` перед обращением к его типам. [Пример загрузки плагина](../../tests/AmApiConsumer/Plugin.cs)

Проект примера по умолчанию собирается с факультативной зависимостью. Для варианта с обязательной зависимостью передайте `-p:Strict=true`. Собирайте из репозитория Advanced Medicine с настроенными инструментами ZED ZONE. Скопируйте получившуюся DLL потребителя в `BepInEx/plugins` рядом с установленным модом. При запуске на изолированном стенде пример записывает результаты вызовов. [Проект примера](../../tests/AmApiConsumer/AmApiConsumer.csproj)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -Command '. .\.tools\env.ps1; dotnet build tests/AmApiConsumer/AmApiConsumer.csproj -c Release'
```

## Реестр пациентов

- `world.LocalPatient` — ключ локального игрока. `world.Get(id)` возвращает снимок с общим HP, HP и состояниями частей тела и объёмом крови в миллилитрах, если он доступен.
- `world.ListPatients()` возвращает страницу пациентов. Передайте `new PatientQuery(PatientKind.NonPlayerCharacter, "имя")` для поиска NPC по части имени. Передавайте `NextCursor` с тем же фильтром для следующей страницы.
- `world.GetMany(ids)` читает до 128 пациентов из одного снимка реестра. Результаты идут в порядке запроса, статус возвращается для каждого ключа. `Get`, `GetMany` и `ListPatients` можно вызывать из фонового потока.

Ключ игрока и курсоры относятся к текущей сессии. Ключ NPC сохраняется в том же мире при повторной загрузке. Здоровье NPC доступно, пока он присутствует в реестре.

## Прогноз и лечение

В одиночной игре локальный игрок может лечить себя и активных NPC. В коопе гость может лечить активных NPC рядом с собой, на одном уровне. Хост проверяет пациента и сохраняет результат, аптечка берётся из инвентаря гостя. Проверяйте `OpenTreatments()` в текущем мире перед вызовом.

Пример выбирает первого NPC и первую доступную аптечку. В интерфейсе плагина подставьте выбранных пользователем пациента, аптечку и часть тела.

```csharp
using System;
using AdvancedMedicine.Api.V1;

var opened = MedicineApi.Connect().OpenCurrentWorld();
if (!opened.IsSuccess) return;

var world = opened.Value;
var patients = world.ListPatients(new(PatientKind.NonPlayerCharacter));
var treatment = world.OpenTreatments();
if (!patients.IsSuccess || patients.Value.Patients.Count == 0 || !treatment.IsSuccess)
    return;

var api = treatment.Value;
var procedure = new ProcedureId("advancedmedicine:medkit");
var kits = api.ListAvailable(world.LocalPatient, procedure);
if (!kits.IsSuccess || kits.Value.Count == 0) return;

var intent = new TreatmentQuoteRequest(patients.Value.Patients[0].Id,
    world.LocalPatient, procedure, kits.Value[0].Reference, new(BodyPart.LeftArm));
var quote = api.Quote(intent);
if (!quote.IsSuccess) return;

Console.WriteLine($"Расход: {quote.Value.Cost.MedkitPoints} очков аптечки");
var request = new TreatmentRequest(Guid.NewGuid(),
    intent with { Target = quote.Value.Target }, quote.Value.PatientRevision)
    { SaveGeneration = quote.Value.SaveGeneration };

// После подтверждения пользователем сохраните request для восстановления и выполните команду.
var result = await api.ApplyAsync(request);
Console.WriteLine(result.IsSuccess ? result.Value.Outcome.ToString() : result.Status.ToString());
```

`Quote` рассчитывает расход и ожидаемый эффект. Для `ApplyAsync` берите ревизию и `SaveGeneration` из прогноза. `Cost.MedkitPoints` — расход в очках заряда, а `HpGainOnSuccess` — ожидаемый прирост общего HP.

## Квитанция и повтор команды

`ApplyAsync` может вернуть `Ok` с квитанцией в ожидании. Проверяйте её `Outcome` и храните исходный `TreatmentRequest` до окончательного результата.

| Результат | Что делать |
| --- | --- |
| `Succeeded` | Используйте `ConfirmedConsumption` и обновите здоровье и инвентарь. |
| `PendingReconciliation` | Запросите `GetReceipt(request.OperationId)`. После переподключения откройте API заново в том же мире. |
| `NoEffect` | Эффекта и расхода нет. Поле `Rejection`, если оно заполнено, объясняет отказ. |
| `ReceiptNotFound` | Проверьте ID и мир. Расход считается неизвестным до сверки. |
| `RevisionConflict`, `PatientNotFound`, `NotApplicable` | Обновите снимок и доступные аптечки. Для нового намерения получите новый прогноз и создайте новый ID. |
| `Busy`, `OperationConflict` | При `Busy` повторите точный исходный запрос чуть позже. При конфликте ID найдите исходную команду или её квитанцию. |
| `NotAuthorized`, `InvalidRequest` | Проверьте врача, аптечку и параметры команды перед новым прогнозом. |
| `WorldUnavailable`, `Unsupported` | Заново откройте мир после загрузки и проверьте доступность лечения в текущем режиме. |

После загрузки сохранения с подтверждённой операцией точный повтор исходного запроса возвращает ту же квитанцию без второго списания. Отмена `ApplyAsync` прерывает ожидание вызывающей стороны. Если провайдер уже принял запрос, он может завершиться, и результат можно сверить по тому же ID.
