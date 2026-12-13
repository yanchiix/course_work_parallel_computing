# Пошукова система з паралельною побудовою індексу

Курсова робота з паралельних обчислень: повнотекстовий пошук по колекції з 20 000 англійських документів (2 ГБ).

- **Інвертований індекс** будується паралельно на власному пулі потоків і зберігається у власній потокобезпечній хеш-таблиці (lock striping).
- **Розширення запиту**: локальна LLM (Ollama, `qwen2.5:1.5b`) додає до запиту синоніми й споріднені слова, тому «footy» знаходить документи зі словом «soccer».
- **Доступ**: REST API, WebSocket з поетапними відповідями, CLI і Web UI.

Стек: C# / .NET 10, ASP.NET Core, Ollama, Docker Compose.

## Зміст

- [Швидкий старт](#швидкий-старт)
- [Архітектура](#архітектура)
- [Датасет](#датасет)
- [REST API](#rest-api)
- [WebSocket `/ws/search`](#websocket-wssearch)
- [CLI](#cli)
- [Web UI](#web-ui)
- [Паралелізм](#паралелізм)
- [Змінні середовища](#змінні-середовища)
- [Структура репозиторію](#структура-репозиторію)

## Швидкий старт

Потрібен лише Docker з Compose v2. Локальний .NET, `.env` чи ручне завантаження моделі не потрібні.

```sh
git clone https://github.com/yanchiix/course_work_parallel_computing.git
cd course_work_parallel_computing
docker compose up
```

Коли в логах з'явиться `Index built: 20000 documents`, система готова: Web UI відкривається на <http://localhost:8080/>, пошук з терміналу — `./search "football match"`.

### Що відбувається при першому запуску

1. Завантажуються образи (`ollama/ollama`, .NET SDK і runtime), збираються образи `search-server` і `dataset-init`.
2. `ollama-init` завантажує модель `qwen2.5:1.5b` (~1 ГБ), а `dataset-init` паралельно генерує датасет (~2 ГБ).
3. Після завершення обох стартує `search-server` і сам будує індекс. Поки він будується, пошук повертає помилку `index_not_built`.

Скільки це триває (Ryzen 7 7840HS, інтернет ~200 Мбіт/с):

| Етап | Час |
|---|---|
| Завантаження образів Ollama і .NET (~4 ГБ) | 3–5 хв (оцінка, залежить від швидкості інтернету) |
| Збірка образів | ~15 с |
| Завантаження моделі й генерація датасету | ~1 хв (сама генерація ~6 с) |
| Побудова індексу | ~3 с |

Якщо образи вже завантажено, від `docker compose up` до першого успішного пошуку минає приблизно 1–1,5 хвилини.

Повторний запуск триває кілька секунд: модель і датасет уже лежать у volumes. Індекс зберігається в пам'яті, тому будується заново при кожному старті сервера.

Потрібно приблизно 15 ГБ вільного місця на диску (найбільше займає образ `ollama/ollama`) і від 4 ГБ пам'яті для Docker.

### Порти

Назовні відкрито лише порт **8080** (REST, WebSocket і Web UI). Якщо він зайнятий, задайте інший:

```sh
SEARCH_SERVER_PORT=9090 docker compose up                    # bash
```

```powershell
$env:SEARCH_SERVER_PORT = 9090; docker compose up            # PowerShell
```

Ollama доступна тільки всередині мережі compose.

### Зупинка і скидання даних

```sh
docker compose down        # зупинити; модель і датасет лишаються у volumes
docker compose down -v     # зупинити й видалити модель і датасет
```

## Архітектура

```mermaid
flowchart LR
    ui[Web UI] -->|WebSocket, REST| server
    cli[CLI] -->|REST| server
    server[search-server] -->|/api/generate| ollama[ollama]
    init[ollama-init] -->|pull моделі| ollama
    gen[dataset-init] -->|запис| dataset[(volume dataset)]
    dataset -->|лише читання| server
    ollama --- models[(volume ollama-models)]
```

### Сервіси docker compose

| Сервіс | Призначення |
|---|---|
| `ollama` | LLM для розширення запиту; модель зберігається у volume `ollama-models` |
| `ollama-init` | Одноразовий: завантажує модель і завершується |
| `dataset-init` | Одноразовий: генерує датасет у volume `dataset` і завершується |
| `search-server` | Індекс, REST API, WebSocket і Web UI; стартує після успішного завершення обох `*-init` |
| `cli` | Клієнт командного рядка; профіль `cli`, тому з `docker compose up` не стартує |

### Компоненти сервера

| Компонент | Що робить |
|---|---|
| [`FixedThreadPool`](src/SearchServer/Threading/FixedThreadPool.cs) | Власний пул потоків |
| [`StripedHashTable`](src/SearchServer/Collections/StripedHashTable.cs) | Власна потокобезпечна хеш-таблиця |
| [`IndexBuilder`](src/SearchServer/Indexing/IndexBuilder.cs) | Паралельна побудова індексу |
| [`IndexService`](src/SearchServer/Indexing/IndexService.cs) | Зберігає поточний індекс і атомарно замінює його після перебудови |
| [`StartupIndexService`](src/SearchServer/Indexing/StartupIndexService.cs) | Запускає першу побудову при старті сервера |
| [`Tokenizer`](src/SearchServer/Indexing/Tokenizer.cs) | Розбиття тексту на слова, спільне для індексу й запитів |
| [`QueryExpander`](src/SearchServer/Search/QueryExpander.cs) | Розширення запиту через Ollama |
| [`KeywordSearcher`](src/SearchServer/Search/KeywordSearcher.cs) | Пошук, TF-IDF-ранжування, фрагменти тексту |
| [`SearchPipeline`](src/SearchServer/Search/SearchPipeline.cs) | Пайплайн пошуку, спільний для REST і WebSocket |

### Пайплайн пошуку

1. **Перевірка запиту** і наявності індексу.
2. **`query_expansion`**: запит надсилається в Ollama (`temperature: 0`, `seed: 42`, тому той самий запит зазвичай дає ті самі слова). Відповідь проходить через той самий токенізатор, дублікати прибираються, лишається не більше 10 слів. Якщо Ollama недоступна або не встигла за 10 с, пошук іде далі тільки за словами запиту.
3. **`keyword_search`**: документи ранжуються за TF-IDF:

   `score(d) = Σ weight(t) · tf(t,d) / |d| · ln(1 + N / df(t))`

   Слово запиту має вагу 1, додане LLM — 0,5; разом додані слова важать не більше половини слів запиту. Оцінки діляться на найкращу, тож перший результат має `score` 1. Повертається до 10 результатів.

Токен — послідовність латинських літер у нижньому регістрі; однолітерні слова і стоп-слова («the», «and» тощо) ігноруються.

## Датасет

Датасет генерує [`DatasetGenerator`](src/DatasetGenerator): 20 000 англійських текстів на 10 тем, разом трохи більше 2 GiB. Генерація детермінована: результат залежить лише від параметрів, а не від кількості потоків.

- **Де лежить:** volume `dataset` (повна назва `search-engine_dataset`), у контейнерах — `/data/dataset`. Сервер монтує його тільки для читання.
- **Файли:** один документ — один `.txt` (UTF-8): перший рядок — заголовок, далі абзаци через порожній рядок.
- **Шлях:** `NNN/NN/NNNNNNN.txt`, не більше 100 файлів у папці.
- **`doc_id`** — шлях файлу відносно кореня датасету з `/`, наприклад `000/42/0004217.txt`.
- **Маркер:** `.dataset.json` у корені зберігає параметри генерації. Якщо вони не змінилися, генерація пропускається, а якщо змінилися — датасет створюється заново.

Переглянути документ:

```sh
docker compose exec search-server cat /data/dataset/000/42/0004217.txt
```

### Параметри генератора

| Змінна | За замовчуванням | Значення |
|---|---|---|
| `DATASET_DOCUMENTS` | `20000` | Кількість документів |
| `DATASET_TOTAL_BYTES` | `2147483648` (2 GiB) | Загальний обсяг; фактичний може бути трохи більшим |
| `DATASET_SEED` | `42` | Seed генератора |
| `DATASET_THREADS` | кількість логічних ядер | Потоки генерації; на вміст не впливають |

### Власний датасет

Створіть поруч із `docker-compose.yml` файл `docker-compose.override.yml` і вкажіть свою папку:

```yaml
services:
  search-server:
    volumes:
      - ./my-documents:/data/dataset:ro
```

Compose підхопить його автоматично при `docker compose up`. Індексуються всі файли `*.txt` у папці та підпапках; файли й папки, назва яких починається з крапки, пропускаються. Шукати можна лише слова з латинських літер. Після зміни файлів перебудуйте індекс (`POST /api/index`) або перезапустіть сервер.

## REST API

Адреса — `http://localhost:8080`. Тіла запитів і відповідей — JSON у UTF-8, назви полів — snake_case. Для запитів з тілом потрібен заголовок `Content-Type: application/json`.

| Метод і шлях | Призначення |
|---|---|
| [`GET /api/health`](#get-apihealth) | Стан сервера й Ollama |
| [`GET /api/stats`](#get-apistats) | Статистика індексу |
| [`POST /api/index`](#post-apiindex) | Побудова або перебудова індексу |
| [`POST /api/search`](#post-apisearch) | Пошук |

Приклади з `curl` наведено для bash. У PowerShell зручніше так:

```powershell
Invoke-RestMethod http://localhost:8080/api/search -Method Post -ContentType application/json -Body '{"query":"football match"}'
```

### `GET /api/health`

Завжди повертає `200`.

| Поле відповіді | Тип | Значення |
|---|---|---|
| `status` | string | Завжди `"ok"` |
| `ollama` | boolean | Чи відповіла Ollama протягом 2 с. При `false` пошук працює без розширення запиту |

```sh
curl http://localhost:8080/api/health
```

```json
{ "status": "ok", "ollama": true }
```

### `GET /api/stats`

Завжди повертає `200`. До завершення першої побудови всі поля дорівнюють `0`.

| Поле відповіді | Тип | Значення |
|---|---|---|
| `documents` | integer | Кількість документів в індексі |
| `index_build_time_ms` | integer | Тривалість останньої побудови, мс |
| `threads_used` | integer | Кількість потоків останньої побудови |

```sh
curl http://localhost:8080/api/stats
```

```json
{ "documents": 20000, "index_build_time_ms": 1162, "threads_used": 16 }
```

### `POST /api/index`

Перебудовує індекс. Відповідь приходить після завершення побудови. До цього моменту пошук працює зі старим індексом, якщо він уже є. Перший індекс сервер будує сам при старті.

| Поле запиту | Тип | Обов'язкове | Значення |
|---|---|---|---|
| `threads` | integer | так | Кількість потоків пулу, від 1 до 64 |

| Поле відповіді `200` | Тип | Значення |
|---|---|---|
| `status` | string | Завжди `"ok"` |
| `documents_indexed` | integer | Кількість проіндексованих документів |
| `time_ms` | integer | Тривалість побудови, мс |

```sh
curl http://localhost:8080/api/index -H "Content-Type: application/json" -d '{"threads": 4}'
```

```json
{ "status": "ok", "documents_indexed": 20000, "time_ms": 3126 }
```

Помилки: `400 invalid_json`, `400 invalid_threads`, `409 index_build_in_progress`, `415 unsupported_media_type`, `500 internal_error`.

### `POST /api/search`

| Поле запиту | Тип | Обов'язкове | Значення |
|---|---|---|---|
| `query` | string | так | Текст запиту, не порожній |
| `mode` | string | ні | Підтримується лише `"keyword"` (значення за замовчуванням) |

| Поле відповіді `200` | Тип | Значення |
|---|---|---|
| `results` | array | До 10 результатів за спаданням `score`; порожній масив, якщо нічого не знайдено |
| `results[].doc_id` | string | Ідентифікатор документа |
| `results[].score` | number | Оцінка від 0 до 1, у першого результату — 1 |
| `results[].snippet` | string | Фрагмент тексту навколо першого збігу |
| `time_ms` | integer | Час обробки запиту разом з розширенням через LLM, мс |

```sh
curl http://localhost:8080/api/search -H "Content-Type: application/json" -d '{"query": "football match"}'
```

```json
{
  "results": [
    {
      "doc_id": "001/21/0012168.txt",
      "score": 1,
      "snippet": "...People who love the goal often compete a crucial stadium. Is the athletic match really better than the league? Many experts believe that the football competes..."
    },
    {
      "doc_id": "001/01/0010112.txt",
      "score": 0.9329,
      "snippet": "...corner passes the tennis; meanwhile the month responds remarkably. The injured football defeats the supporter, and the result reacts quickly. The match guides the..."
    }
  ],
  "time_ms": 1406
}
```

Приклад скорочено до двох результатів.

Помилки: `400 invalid_json`, `400 invalid_query`, `400 invalid_mode`, `409 index_not_built`, `415 unsupported_media_type`, `500 internal_error`.

### Помилки

Усі помилки з таблиці мають однакове тіло:

| Поле | Тип | Значення |
|---|---|---|
| `error` | string | Стабільний код помилки |
| `message` | string | Опис для людини; текст може змінюватися |

```json
{ "error": "invalid_query", "message": "Query must not be empty." }
```

| HTTP | `error` | Коли виникає |
|---|---|---|
| 400 | `invalid_json` | Порожнє тіло, некоректний JSON, не об'єкт або поле не того типу |
| 400 | `invalid_query` | `query` немає, він `null`, порожній або складається з пробілів |
| 400 | `invalid_mode` | `mode` не дорівнює `"keyword"` |
| 400 | `invalid_threads` | `threads` немає, він не цілий або поза межами 1–64 |
| 400 | `websocket_required` | Звичайний HTTP-запит на `/ws/search` |
| 409 | `index_not_built` | Пошук до завершення першої побудови індексу |
| 409 | `index_build_in_progress` | `POST /api/index`, поки інша побудова ще триває (зокрема початкова) |
| 415 | `unsupported_media_type` | `Content-Type` не `application/json` |
| 500 | `internal_error` | Непередбачена помилка сервера |

На невідомий шлях сервер відповідає `404`, на непідтримуваний метод — `405`; обидві відповіді без тіла.

## WebSocket `/ws/search`

Адреса — `ws://localhost:8080/ws/search`. Виконується той самий пайплайн, що й у `POST /api/search`, але кожен етап надсилається окремим повідомленням, щойно завершиться. Усі повідомлення — текстові, у форматі JSON.

### Запит клієнта

| Поле | Тип | Обов'язкове | Значення |
|---|---|---|---|
| `query` | string | так | Текст запиту, не порожній |
| `mode` | string | ні | Як у `POST /api/search` |

```json
{ "query": "football match" }
```

Повідомлення має бути не більшим за 16 КБ. Після `done` або `error` з'єднання лишається відкритим і можна надсилати наступний запит. Запити в одному з'єднанні обробляються по черзі.

### Відповіді сервера

На кожен запит приходять три повідомлення саме в такому порядку.

**1. `query_expansion`** — запит розширено:

| Поле | Тип | Значення |
|---|---|---|
| `stage` | string | `"query_expansion"` |
| `data.original` | string | Запит без пробілів на початку й у кінці |
| `data.expanded_terms` | array of string | Слова, додані LLM (до 10); порожній масив, якщо Ollama недоступна |

```json
{ "stage": "query_expansion", "data": { "original": "football match", "expanded_terms": ["soccer", "game", "cricket"] } }
```

**2. `keyword_search`** — пошук завершено:

| Поле | Тип | Значення |
|---|---|---|
| `stage` | string | `"keyword_search"` |
| `data.results` | array | Результати в тому самому форматі, що й у `POST /api/search` |
| `data.time_ms` | integer | Тривалість лише цього етапу, мс |

```json
{ "stage": "keyword_search", "data": { "results": [{ "doc_id": "001/21/0012168.txt", "score": 1, "snippet": "..." }], "time_ms": 12 } }
```

**3. `done`** — обробку завершено, поля `data` немає:

```json
{ "stage": "done" }
```

### Етап `error`

Якщо запит не можна виконати, замість етапів приходить одне повідомлення, а з'єднання лишається відкритим:

| Поле | Тип | Значення |
|---|---|---|
| `stage` | string | `"error"` |
| `data.error` | string | Код помилки |
| `data.message` | string | Опис для людини |

```json
{ "stage": "error", "data": { "error": "invalid_query", "message": "Query must not be empty." } }
```

Можливі коди: `invalid_json` (зокрема для бінарного або завеликого повідомлення), `invalid_query`, `invalid_mode`, `index_not_built`, `internal_error`. Їхнє значення таке саме, як у [таблиці помилок](#помилки). Лише `internal_error` може прийти вже після частини етапів.

### Коди закриття

| Код | Коли |
|---|---|
| `1000` | Відповідь на закриття з боку клієнта |
| `1001` | Сервер зупиняється |

## CLI

CLI працює в Docker, тож .NET не потрібен. Сервер має бути запущений. Скрипти лежать у корені репозиторію: `search` для bash і `search.cmd` для Windows; обидва викликають `docker compose run --rm cli`. При першому виклику збирається образ `cli`.

| Дія | bash | PowerShell |
|---|---|---|
| Пошук | `./search "football match"` | `.\search "football match"` |
| Пошук за словом, що збігається з назвою команди | `./search search stats` | `.\search search stats` |
| Перебудова індексу | `./search index --threads 8` | `.\search index --threads 8` |
| Статистика індексу | `./search stats` | `.\search stats` |
| Стан сервера й Ollama | `./search health` | `.\search health` |
| Довідка | `./search help` | `.\search help` |

У `cmd.exe` префікс не потрібен: `search "football match"`.

```text
$ ./search stats
Documents:         20,000
Index build time:  1,162 ms
Threads used:      16
```

### Адреса сервера

За замовчуванням CLI звертається до `http://search-server:8080` у мережі compose. Іншу адресу задає параметр `--server` або змінна `SEARCH_SERVER_URL`; параметр має пріоритет:

```sh
./search --server http://192.168.1.10:8080 health
SEARCH_SERVER_URL=http://192.168.1.10:8080 ./search health
```

CLI запускається в контейнері, тому `localhost` для нього — це сам контейнер, а не ваш комп'ютер. Для сервера на своєму комп'ютері в Docker Desktop використовуйте `http://host.docker.internal:8080`.

### Коди виходу

| Код | Значення |
|---|---|
| 0 | Успіх |
| 1 | Неправильні аргументи |
| 2 | Сервер повернув помилку (наприклад, індекс ще будується) |
| 3 | Сервер недоступний |

## Web UI

Адреса — <http://localhost:8080/>. Це статична сторінка без фреймворків, яку віддає сам `search-server`.

- **Пошук** іде через WebSocket. Етапи `query_expansion` → `keyword_search` → `done` підсвічуються, коли приходить їхнє повідомлення, з часом від надсилання запиту.
- **Розширення запиту**: видно початковий запит і слова, які додала LLM.
- **Результати**: `doc_id`, `score` і фрагмент тексту, де слова запиту й додані слова підсвічено різними кольорами.
- **Індекс**: поточна статистика й перебудова з вибором кількості потоків.
- **Стан**: сервер, Ollama і WebSocket. Після розриву сторінка перепідключається сама.

## Паралелізм

Паралельну частину написано без `System.Collections.Concurrent`, `ThreadPool`, `Task.Run`, `Parallel` і PLINQ.

**Пул потоків.** `FixedThreadPool` — це фіксована кількість `Thread` і черга задач на кільцевому буфері. Вільні потоки чекають на `Monitor.Wait`, нова задача будить один з них через `Monitor.Pulse`. `WaitAll` чекає завершення всіх задач і передає викликачу винятки з потоків.

**Хеш-таблиця.** `StripedHashTable` розв'язує колізії ланцюжками. Замість одного локу на всю таблицю є 256 локів, кожен захищає свій сегмент бакетів, тож потоки з різними словами майже не заважають один одному. Під час збільшення таблиці всі локи захоплюються в однаковому порядку, тому взаємного блокування немає.

**Побудова індексу.** Документи діляться на пачки по 32, кожна пачка — одна задача пулу. Потік рахує частоти слів своєї пачки локально і лише потім записує підсумки у спільну таблицю. Завдяки цьому захоплень локів у сотні разів менше, ніж при записі кожного слова окремо.

Час побудови, медіана трьох запусків у Docker на Ryzen 7 7840HS (8 ядер, 16 логічних):

| Потоків | 1 GiB, мс | Прискорення | 2 GiB, мс | Прискорення |
|---:|---:|---:|---:|---:|
| 1 | 6969 | 1,0× | 11235 | 1,0× |
| 2 | 3626 | 1,9× | 5831 | 1,9× |
| 4 | 1824 | 3,8× | 3126 | 3,6× |
| 8 | 999 | 7,0× | 1741 | 6,5× |
| 16 | 664 | 10,4× | 1162 | 9,7× |

До 8 потоків прискорення майже лінійне. Далі виграш менший, бо фізичних ядер лише 8. Перша побудова після старту сервера довша за наведені значення: код ще не скомпільовано JIT-компілятором, а в цей самий час завантажується модель Ollama.

Повторити замір: `./search index --threads N`.

## Змінні середовища

Усі мають значення за замовчуванням. Ці можна задати перед `docker compose up` (або перед `./search` для останньої):

| Змінна | За замовчуванням | Значення |
|---|---|---|
| `SEARCH_SERVER_PORT` | `8080` | Порт сервера на вашому комп'ютері |
| `INDEX_THREADS` | кількість логічних ядер (до 64) | Потоки для побудови індексу при старті, 1–64; некоректне значення ігнорується |
| `OLLAMA_MODEL` | `qwen2.5:1.5b` | Модель для розширення запиту |
| `OLLAMA_TIMEOUT_SECONDS` | `10` | Скільки секунд чекати на відповідь Ollama під час пошуку |
| `DATASET_DOCUMENTS` | `20000` | Див. [параметри генератора](#параметри-генератора) |
| `DATASET_TOTAL_BYTES` | `2147483648` | Там само |
| `DATASET_SEED` | `42` | Там само |
| `DATASET_THREADS` | кількість логічних ядер | Там само |
| `SEARCH_SERVER_URL` | `http://search-server:8080` | Адреса сервера для CLI |

Ще дві змінні `docker-compose.yml` задає сам: `OLLAMA_URL` (`http://ollama:11434`) і `DATASET_PATH` (`/data/dataset`). Вони знадобляться лише при запуску сервера без Docker.

## Структура репозиторію

```text
├── docker-compose.yml        сервіси, volumes, значення змінних за замовчуванням
├── search, search.cmd        запуск CLI для bash і Windows
├── CLAUDE.md                 правила розробки
├── docs/PROMPTS.md           журнал промптів до Claude Code
└── src/
    ├── SearchServer/
    │   ├── Api/              REST-ендпоінти, WebSocket, помилки
    │   ├── Collections/      хеш-таблиця з lock striping
    │   ├── Dataset/          розташування датасету
    │   ├── Indexing/         токенізатор, побудова і зберігання індексу
    │   ├── Ollama/           клієнт Ollama
    │   ├── Search/           розширення запиту, ранжування, пайплайн
    │   ├── Threading/        пул потоків
    │   └── wwwroot/          Web UI
    ├── SearchCli/            клієнт командного рядка
    └── DatasetGenerator/     генератор датасету
```
