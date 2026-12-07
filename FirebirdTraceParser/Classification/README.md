# Classification

Чистые функции классификации над готовыми моделями. Без состояния, без аллокаций,
потокобезопасны; правила — код, а не rules.json (засеянная пользовательская копия rules.json
не обновляется при апгрейде, классификация обязана быть одинаковой на всех установках).

## `StatementClassifier`

`Classify(string? sql) → StatementKind` — происхождение SQL-высказывания: User / Catalog /
Monitoring / Session (см. [`Models/Enums/StatementKind`](../Models/Enums/StatementKind.cs)).
Используется ленивым свойством `StatementEventBase.Kind` → `EventBase.StatementKind`
(фильтр «Statement Kind» и сортировка). Порядок правил, формат «код-вью» и исключения
задокументированы в XML-doc классификатора.
