# CLAUDE.md

Курсова робота: пошукова система на **C# / .NET 10** з **паралельною побудовою інвертованого індексу** та **query expansion через Ollama**. Доступ — REST API + WebSocket.

Правила нижче обов'язкові для всього коду в репозиторії. Якщо задача суперечить жорсткій вимозі, зупинись і спитай, а не шукай обхідний шлях.

---

## 1. Жорсткі вимоги (не порушувати)

### 1.1. Інвертований індекс — власна потокобезпечна хеш-таблиця

- Хеш-таблицю реалізуй **самостійно** поверх масивів (`T[]`) і списків (`List<T>`): бакети, обробка колізій (ланцюжки або відкрита адресація), resize/rehash.
- Потокобезпечність через **lock striping**: масив об'єктів-локів (сегментів), сегмент для ключа визначається з хешу (`hash % segmentCount` або `hash & (segmentCount - 1)`). Ніякого одного глобального локу на всю таблицю.
- Resize має бути коректним при конкурентному доступі (наприклад, захоплювати всі локи сегментів у фіксованому порядку, щоб не було deadlock).
- Дозволені примітиви синхронізації: `lock` / `Monitor`, `Interlocked`, `Volatile`, `ReaderWriterLockSlim`.
- **ЗАБОРОНЕНО у всьому коді проєкту** — простір імен `System.Collections.Concurrent`: `ConcurrentDictionary`, `ConcurrentBag`, `ConcurrentQueue`, `ConcurrentStack`, `BlockingCollection`, `Partitioner` тощо.
- Для самого індексу також **не використовувати** `Dictionary<,>`, `HashSet<>`, `SortedDictionary<,>`, `System.Collections.Immutable` як внутрішнє сховище — інакше таблиця не «власна».

### 1.2. Пул потоків — власна реалізація

- Робочі потоки — тільки `System.Threading.Thread` (фіксована кількість, `IsBackground = true`, осмислені `Name`).
- Черга задач — власна (кільцевий буфер на масиві або `List<T>`), захищена `lock`; очікування/сигналізація — `Monitor.Wait` / `Monitor.Pulse` / `Monitor.PulseAll`.
- `Monitor.Wait` завжди викликай у циклі `while (умова)`, а не в `if`.
- Обов'язково: коректне завершення (shutdown + `PulseAll` + `Join`), очікування завершення всіх задач (власний лічильник на `Monitor` / `Interlocked`), перехоплення винятків у воркерах і передача їх викликачу — воркер не повинен тихо вмирати.
- **ЗАБОРОНЕНО для побудови індексу:** `ThreadPool`, `Task.Run`, `Task.Factory.StartNew`, `Parallel.For` / `Parallel.ForEach` / `Parallel.Invoke`, PLINQ (`AsParallel`), `System.Threading.Channels`, `async/await` як засіб розпаралелювання.
- Поза побудовою індексу (ASP.NET Core, обробка HTTP/WebSocket, `HttpClient` до Ollama) `async/await` дозволено — це I/O, а не розпаралелювання обчислень. Але індекс будується тільки через власний пул.

### 1.3. Запуск: `docker compose up` зі свіжого клону

- `git clone … && docker compose up` має підняти всю систему **без жодних ручних кроків**: без `.env`, без ручного `ollama pull`, без завантаження датасету руками, без локально встановленого .NET SDK.
- Ollama — окремий сервіс у `docker-compose.yml` (образ `ollama/ollama`), моделі зберігаються в named volume.
- Модель завантажується автоматично (наприклад, окремий одноразовий сервіс `ollama-init`, що виконує `ollama pull <model>`; застосунок стартує після нього через `depends_on: condition: service_completed_successfully`).
  - В образі `ollama/ollama` немає `curl` — для healthcheck використовуй `ollama list`.
- Застосунок збирається multi-stage `Dockerfile` (`mcr.microsoft.com/dotnet/sdk:10.0` → `mcr.microsoft.com/dotnet/aspnet:10.0`).
- Уся конфігурація — через змінні оточення з дефолтами прямо в `docker-compose.yml` (`OLLAMA_URL`, `OLLAMA_MODEL`, порти, шлях до даних). Жодних абсолютних шляхів хост-машини.
- Shell-скрипти, що потрапляють у контейнер, — **тільки з LF** (розробка на Windows; CRLF ламає `#!/bin/sh`). Тримай це в `.gitattributes`.
- Модель Ollama: **`qwen2.5:1.5b`** (легка, працює на CPU). Значення за замовчуванням для `OLLAMA_MODEL`; та сама назва — у README.

### 1.4. REST API та WebSocket — строго за специфікацією

- Специфікація — розділ 2 нижче (фіксований контракт від викладача; README містить той самий контракт). Реалізація має **точно** відповідати README: шляхи, методи, параметри, формат JSON (імена полів, регістр, типи), коди статусів, формат помилок, формат WebSocket-повідомлень.
- Ніяких «додаткових зручностей» в API, яких немає в специфікації.
- Будь-яка зміна API — в одному коміті з оновленням README.

### 1.5. Коміти — Conventional Commits, атомарні

- Формат: `<type>(<optional scope>): <опис>` — типи: `feat`, `fix`, `docs`, `chore`, `refactor`, `test`.
- Коміт = **логічно завершений крок**; зазвичай 1–4 коміти на одне завдання. Не змішувати рефакторинг з новою функціональністю.
- Дрібні виправлення, опечатки та форматування **не комітяться окремо** — вони входять у коміт того кроку, до якого належать.
- Кожен коміт має збиратися (`dotnet build` без помилок).
- Опис у наказовому способі, коротко, без крапки в кінці; одна мова для всіх комітів.
- Не комітити `bin/`, `obj/`, `.idea/`, секрети, моделі Ollama, згенеровані індекси.

### 1.6. Єдиний стиль коду

- Стиль задається `.editorconfig` у корені — його не обходити і не дублювати іншими налаштуваннями.
- Перед комітом: `dotnet format --verify-no-changes` має проходити.

---

## 2. Специфікація API

Контракт **фіксований викладачем**: шляхи, назви полів і структуру відповідей змінювати не можна. Нові ендпоінти, поля чи значення не додавати без підтвердження.

### 2.1. Загальні правила

- Тіла запитів і відповідей — JSON, `Content-Type: application/json; charset=utf-8`.
- Імена полів — **snake_case** рівно як у контракті (`doc_id`, `time_ms`, `documents_indexed`…). ASP.NET Core за замовчуванням пише camelCase — налаштуй `JsonNamingPolicy.SnakeCaseLower` (або явні `[JsonPropertyName]`) і перевір тестом.
- `time_ms`, `index_build_time_ms` — цілі числа, мілісекунди (`Stopwatch`).
- `score` — `double` у діапазоні `[0, 1]` (нормалізований), `results` відсортовано за `score` за спаданням, не більше 10 результатів.
- `snippet` — фрагмент тексту документа навколо першого збігу.

### 2.2. REST

#### `GET /api/health`

```json
{ "status": "ok", "ollama": true }
```

- Завжди `200`. `ollama` — `true`, якщо Ollama відповідає на `GET /api/version` протягом 2 с; інакше `false` (сервіс при цьому живий). Модель гарантує `ollama-init`, який завершується до старту сервера.

#### `POST /api/index`

Запит:

```json
{ "threads": 4 }
```

Відповідь `200`:

```json
{ "status": "ok", "documents_indexed": 2000, "time_ms": 1234 }
```

- `threads` — обов'язкове ціле, `1 ≤ threads ≤ 64`. Це кількість потоків **власного** пулу (розділ 1.2).
- Запит синхронний: відповідь приходить після завершення побудови.
- Новий індекс будується окремо і атомарно підміняє старий. Поки йде перебудова, пошук обслуговується старим індексом (якщо він є).

#### `POST /api/search`

Запит:

```json
{ "query": "text", "mode": "keyword" }
```

Відповідь `200`:

```json
{
  "results": [{ "doc_id": "...", "score": 0.95, "snippet": "..." }],
  "time_ms": 56
}
```

- `query` — обов'язковий непорожній рядок (після `Trim`).
- `mode` — необов'язковий, за замовчуванням `"keyword"`. Підтримується тільки `"keyword"`; інші значення → `400 invalid_mode`.
- Немає збігів → `200` з `"results": []`.

#### `GET /api/stats`

```json
{ "documents": 2000, "index_build_time_ms": 1234, "threads_used": 4 }
```

- Завжди `200`. До першої побудови індексу всі три поля дорівнюють `0`.

### 2.3. WebSocket `/ws/search`

Клієнт надсилає текстове повідомлення:

```json
{ "query": "search text" }
```

Сервер відповідає **по одному повідомленню на етап**, строго в такому порядку:

```json
{ "stage": "query_expansion", "data": { "original": "...", "expanded_terms": ["..."] } }
{ "stage": "keyword_search",  "data": { "results": [ ... ], "time_ms": 12 } }
{ "stage": "done" }
```

- `results` — у тому самому форматі, що й у `POST /api/search`.
- `keyword_search` шукає за оригінальним запитом разом з `expanded_terms`.
- Якщо Ollama недоступна або не відповіла вчасно, етап `query_expansion` все одно надсилається з `"expanded_terms": []`, і пошук продовжується (без помилки).
- Після `done` з'єднання лишається відкритим, і клієнт може надіслати наступний запит. Запити в одному з'єднанні обробляються послідовно.
- Помилка запиту: сервер надсилає одне повідомлення й **не** закриває з'єднання. Перевірка запиту відбувається до будь-якого етапу, тож після помилки інші етапи вже не надсилаються:

```json
{ "stage": "error", "data": { "error": "invalid_query", "message": "Query must not be empty" } }
```

- Звичайний HTTP-запит (не WebSocket upgrade) на `/ws/search` → `400`.

### 2.4. Помилки REST

Формат тіла для всіх помилок:

```json
{ "error": "invalid_query", "message": "Query must not be empty" }
```

`error` — стабільний машинний код (snake_case), `message` — людський опис (може змінюватися).

| Ситуація | HTTP | `error` |
|---|---|---|
| Тіло не JSON, не той тип поля, порожнє тіло | 400 | `invalid_json` |
| `query` відсутній, `null`, порожній або тільки пробіли | 400 | `invalid_query` |
| `mode` не `"keyword"` | 400 | `invalid_mode` |
| `threads` відсутній, не ціле, `< 1` або `> 64` | 400 | `invalid_threads` |
| `Content-Type` не `application/json` | 415 | `unsupported_media_type` |
| Пошук (REST або WS) до першої побудови індексу | 409 | `index_not_built` |
| `POST /api/index`, поки вже йде побудова | 409 | `index_build_in_progress` |
| Непередбачена помилка | 500 | `internal_error` (без stack trace у відповіді) |

Для WebSocket ті самі коди `error` передаються в повідомленні `stage: "error"` (HTTP-статусу там немає).

Стандартні відповіді ASP.NET Core (`ProblemDetails`, порожній `400`/`415`) мають бути замінені на цей формат.

---

## 3. Перевірка перед комітом

```sh
dotnet build
dotnet test
dotnet format --verify-no-changes
```

Перевірка на заборонені API (має повертати порожній результат):

```sh
rg -n "System\.Collections\.Concurrent|Concurrent(Dictionary|Bag|Queue|Stack)|BlockingCollection|ThreadPool\.|Task\.Run|Task\.Factory\.StartNew|Parallel\.(For|ForEach|Invoke)|AsParallel|System\.Threading\.Channels" --glob "*.cs"
```

`Task.Run` / `ThreadPool` можуть знадобитись хіба що поза індексом — кожен такий випадок обґрунтуй у коментарі; у коді побудови індексу — ніколи.

Інтеграційна перевірка: `docker compose down -v && docker compose up --build` має піднятись з нуля.

---

## 4. Стиль C# (коротко; деталі — в `.editorconfig`)

- `Nullable` увімкнено — не глушити попередження через `!` без причини.
- File-scoped namespaces, `using` поза namespace, `System.*` першими.
- Іменування: `PascalCase` — типи, методи, властивості, константи; `_camelCase` — приватні поля; `camelCase` — локальні змінні й параметри; `I` — префікс інтерфейсів; `Async` — суфікс асинхронних методів.
- Фігурні дужки завжди, навіть для однорядкових `if`.
- Потокобезпечні класи документуй XML-коментарем: що захищає який лок і які інваріанти.
