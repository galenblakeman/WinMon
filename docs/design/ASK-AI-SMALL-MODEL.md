# Ask AI small model plan

**Status:** the test set and its runner were built on 2026-12-23. The stock models were scored the same day and none passes. 2B and 4B were each trained twice. The second 4B passed the development questions but not the final ones, so no model has passed. The final questions are used up.

The goal is the smallest local model that passes the WinMon test, starting with Qwen3.5-2B fine-tuned in Unsloth Desktop. Move down to 0.8B if it passes, or up to 4B if it does not.

## What the model learns

WinMon already routes common questions to readings by keyword for local providers. That leaves two jobs for the model:

1. Answer from supplied readings with correct numbers and units, no invented causes, and a clear "unavailable" when data is missing.
2. Call `read_winmon_data` when keyword routing finds no match.

Do not train on the source code or on readings from a real PC. Live values always come from the tool.

## Development machine

- RTX 5080 with 16 GB of VRAM, about 2.8 GB in use when checked.
- Unsloth 0.1.940-beta. Its installed code handles a `tools` column and `tool_calls` in training rows, although its docs do not describe them.
- Qwen3.5-9B Q8 GGUF is downloaded. So are the stock 0.8B, 2B and 4B Q8 files, in `artifacts/model-eval/models`. The full 2B and 4B weights that training needs are in the Hugging Face cache.

## 1. Test set and baseline

The set has 302 questions in [questions.json](../../tests/WinMon.Tests/ModelEval/questions.json). Never train on any of them.

| Job | Development | Final |
|---|---|---|
| Choose the reads (12 are follow-up rounds) | 100 | 66 |
| Answer without a read | 20 | 10 |
| Answer from a supplied reading | 71 | 35 |

- Score the two jobs separately. Only questions that WinMon's keyword routing leaves to the model count towards tool choice. A test sends each first-round question through the real Ask AI window and fails if WinMon handles it, or if the runner's request differs from the app's.
- Compare reads by what WinMon would run. It takes most periods from the question, so different arguments can mean the same read.
- An answer fails if it lacks a required value, contains a number that the reading does not support, or does not say that a missing value is missing. No test checks that WinMon would route each answer question to the reading it is paired with.
- Run stock 0.8B, 2B and 4B, with 9B as a reference. Record the quantization and whether thinking was on.
- Pass mark: at least 95% correct reads and no invented numbers. If stock 2B passes, skip its training and try 0.8B.

The 20 prompts in [the live regression checklist](../ASK-AI-LIVE-REGRESSION.md) stay a manual check in step 6. Most are follow-ups that need the earlier chat.

### Run it

Unload any model in Unsloth Desktop first, since it holds GPU memory. Serve one model on this PC. The first line lets the server find Unsloth's CUDA libraries; without it, the model runs on the CPU:

```powershell
$env:PATH = "$HOME\.unsloth\studio\unsloth_studio\Lib\site-packages\torch\lib;$env:PATH"
& "$HOME\.unsloth\llama.cpp\build\bin\Release\llama-server.exe" -m <model.gguf> --host 127.0.0.1 --port 9931 -ngl 99 -c 32768 -np 4 --jinja --reasoning off
```

`--reasoning off` matches how Unsloth Desktop was serving Qwen3.5-9B on this PC. Put the setting in the label if you change it.

Then, from the repository root:

```powershell
$env:WINMON_EVAL_LABEL = 'qwen3.5-2b-q8'; $env:WINMON_EVAL_OUTPUT = "$PWD\artifacts\model-eval"
dotnet test tests/WinMon.Tests -c Release -m:1 -p:UseSharedCompilation=false --filter Name=RunAgainstLocalServer --logger "console;verbosity=normal"
```

It prints the scores and writes one JSON line per question. These `WINMON_EVAL_` variables are optional:

| Variable | Use |
|---|---|
| `SPLIT` | `final` runs the final questions; the default is `dev` |
| `ADDRESS`, `MODEL`, `KEY` | Another local server, such as Unsloth Desktop |
| `PARALLEL` | Requests at once, 4 by default; match the server's `-np` |
| `FILTER`, `EVERY` | Only IDs with this prefix, or every nth question, for a quick check |

A request that takes over two minutes fails, as it would in WinMon.

## 2. Training data

Add an on-demand exporter to `WinMon.Tests` that calls `AiDataTool.RequestBody`, so prompts and the tool schema match the app. Start with about 1,500 rows, using made-up process names and values:

| Share | Type |
|---|---|
| 45% | Readings to answer |
| 30% | Question to tool call, including multi-step |
| 15% | Missing data, false premises, unknown processes |
| 10% | General questions that need no tool |

- Use prompts from the existing Ask AI tests as seeds, and keep the test set separate.
- Take correct tool calls from code. Draft answers with templates or a local open-weight model, and check every number by script. Check a cloud provider's terms before training on its output.
- Leave out `start` and `end`, which WinMon offers only to cloud models.
- Use the same dataset for every model size.

Each JSONL row has this shape:

```json
{"messages":[{"role":"system","content":"..."},{"role":"user","content":"..."},{"role":"assistant","content":"","tool_calls":[]}],"tools":[]}
```

To write the files again after a change to the tool schema or instructions:

```powershell
$env:WINMON_TRAIN_OUTPUT = "$PWD\artifacts\model-eval\training"; dotnet test tests/WinMon.Tests -c Release -m:1 -p:UseSharedCompilation=false --artifacts-path artifacts/verify/build --filter "Name=WriteTrainingRows"
```

## 3. Train 2B in Unsloth

| Setting | Value |
|---|---|
| Model | `unsloth/Qwen3.5-2B` |
| Method | 16-bit LoRA. Unsloth lists about 5 GB of VRAM and advises against 4-bit QLoRA for Qwen3.5 |
| Format | `chatml` |
| Context | 8192. The default of 2048 is too short: a question with the instructions and tool schema measured about 2,900 tokens before any readings |
| Rank / alpha | 16 / 16 |
| Learning rate | 2e-4; try 1e-4 if it overfits |
| Batch / accumulation | 2 / 8; use 1 / 16 if memory runs out |
| Epochs | 2 |
| Train on Completions | On (off by default) |

Upload `winmon-train.jsonl`, and run `winmon-train-50.jsonl` first. In the token preview, check that the tools appear, nothing is cut off, and only assistant text is trained.

## 4. Export and test

Export GGUF at Q8_0 and Q4_K_M, then run the development questions on both exported files. Do not assume Q4 matches Q8. A chat template mismatch can break a model that trained well.

## 5. Choose the next size

| 2B result | Next step |
|---|---|
| Passes | Train 0.8B on the same data; keep it only if it also passes |
| Fails in specific categories | Add or fix examples there and retrain 2B once |
| Still fails | Train 4B with batch 1 / accumulation 16 (about 10 GB of VRAM listed) |
| 4B also fails | Shorten WinMon's local prompt and tool schema before trying anything larger |

Use the development questions for every decision above. Run the final questions once, on the model you intend to keep. If you change the model after that, write new final questions.

9B needs about 22 GB for 16-bit LoRA, so it cannot be trained on this GPU.

## 6. Use it in WinMon

1. Load the chosen model in Unsloth and create a key under **Settings → API**.
2. In WinMon, choose **Unsloth Desktop**, check the port (8888 by default), enter the key, and turn on data sharing.
3. Run the 20 live regression prompts.

## 7. Candidate WinMon changes

These come from the second trained 2B's 38 wrong reads over three runs, its answers, and the code at the time. Problems 1 and 2 are built and measured; see [Watching an app by name](#watching-an-app-by-name-2026-12-23) and [Second trained 4B](#second-trained-4b-2026-12-23). The others are not built.

| Order | Problem | Change | New training rows? |
|---|---|---|---|
| 1 | `sample_performance` takes only a process ID, which the live ranking does not show. "Find the busiest process and watch it" failed in all three runs with a made-up ID. | Accept `application` and resolve the ID in WinMon, or show IDs in the ranking. | Yes |
| 2 | App use over a period is read as system history, as in "What did I use the GPU for yesterday?". Wrong reads with `history_interval` are the largest group, 9 of 38 including problem 3. The instruction to use it for today and yesterday may encourage this. | Say that "which app" or a named app over a period means `app_usage`, and that peaks and trends mean `history`. | Yes |
| 3 | A question with one clock time, such as "today at 11:20", gets `history_interval`, which needs an interval. | For local models, correct the call to that moment, as WinMon already does for a stray `usage_period`. | No |
| 4 | An answer can still hold a number that is not in the reading, such as 24.9 °C for 91 °C. | Flag such numbers before showing the answer. Correct sums, unit conversions and ranks must pass; the first test grader rejected them. | No |

Two smaller safeguards, neither needing new rows:

- Catch `<tool_call>` text in a reply instead of showing it as the answer. Stock 9B and the first trained 2B wrote it; the second trained 2B did not.
- Ask the server to turn thinking off where it supports that. Every score here was measured with it off.

Do not add keyword rules for single failed questions. They raise the test score without helping new wordings.

Make one change at a time and rerun the development questions before and after. The final questions stay unused until a model passes.

## Risks

- WinMon does not send a thinking setting, so the server decides. Unsloth Desktop was serving 9B with thinking off, but check this for each model you load: thinking can use up the two minutes of work WinMon allows per question.
- If the tool schema or instructions change, regenerate the data, retest, and retrain if scores drop.
- Keep the data and model local, with Hugging Face upload off.

## References

- [Qwen3.5 fine-tuning](https://unsloth.ai/docs/models/qwen3.5/fine-tune)
- [Unsloth Studio settings](https://unsloth.ai/docs/new/studio/start)
- [GGUF export](https://unsloth.ai/docs/basics/inference-and-deployment/saving-to-gguf)

## What landed

### Test set and runner, 2026-12-23

- `tests/WinMon.Tests/ModelEval` holds the questions, a made-up PC's readings written by the app's own formatters, the grader and the runner.
- The plan began with about 150 questions scored together. It now has 302, split into development and final sets, with tool choice and answers scored separately.
- Asked on their own, 5 of the 20 live regression prompts (01, 02, 06, 10 and 14) are handled by keyword routing.
- A 16-question trial of stock Qwen3.5-9B Q8 confirmed that the runner works. It is not a baseline: the server had not found the CUDA libraries, so it ran on the CPU at about 6 tokens per second, and 5 questions timed out. Thinking was left on the template's default.
- `process_history` cannot work as a local model's first read unless keyword routing already recognized the question. WinMon refuses its period and stops. The set therefore tests it only in follow-up rounds.

### Stock baseline, 2026-12-23

Development questions, Q8_0, thinking off, llama.cpp on the RTX 5080. Each model ran three times because WinMon sends no temperature, so replies vary. The ranges cover the three runs.

| Model | Right reads (of 100) | Right to skip a read (of 20) | Right answers (of 71) | Answers with a number not in the reading | Median time |
|---|---|---|---|---|---|
| 0.8B | 13–18 | 10–11 | 39–45 | 17–22 | 0.3 s |
| 2B | 50–54 | 15–17 | 40–47 | 19–26 | 0.4 s |
| 4B | 68–72 | 17–18 | 53–55 | 8–12 | 0.8 s |
| 9B | 72–73 | 17–18 | 57–59 | 8–9 | 1.2 s |

- No stock model passes. The final questions have not been run.
- The first scorer was too strict. Before these runs it was changed to accept simple arithmetic on the reading, unit conversions, durations in words and table ranks, and two tool questions gained a second accepted answer. Some advice, such as suggested RAM sizes, still counts as an invented number, so treat that column as an upper bound and read the failures.
- These scores judge the first attempt. WinMon tells the model when it refuses a call and lets it try again, so the app can recover from some of these failures.
- 36 of 9B's 82 failed reads across the three runs were refused calls for past activity that included a `usage_period` or `local_time` argument. WinMon takes the period from the question for local models, so this was fixed in the app before any training; see the next section.
- 4B and 9B sometimes write `<tool_call>` markup on the last round, 4 to 9 times per run.

### Stray period arguments, 2026-12-23

Models attached `usage_period`, which only `app_usage` and `both` accept, to other reads, and WinMon refused the whole call. Two changes in `AiDataTool`:

- The tool schema now says which scopes take `usage_period`. This applies to every provider.
- For a local model's first request, WinMon drops the argument when the question itself gives a period it can use. Otherwise it still refuses, so the model can try again. Cloud models are unchanged, because their questions can be in languages the period parser does not read.

First-round read questions passed, of 92, three runs each:

| Model | Before (6 runs) | Schema text only | Both changes |
|---|---|---|---|
| 2B | 49–50 | 50–53 | 51–57 |
| 4B | 59–66 | 60–67 | 60–72 |
| 9B | 67–70 | 71–73 | 76–80 |

Refused calls carrying the argument fell from about 12 to 1 per run for 9B, 9 to 1 for 4B, and 12 to 6 for 2B. The questions that need no read and the follow-up rounds stayed within the baseline's range, give or take one or two. No cloud model was tested with the new schema text.

What is left is mostly the wrong scope or a missing app name, which training can address. The refusal message was fixed next.

### Refusal message for local models, 2026-12-23

A refused read of past activity told every model to send `start` and `end`, which only cloud models are offered. Local models now get a message that names only fields they have and says WinMon takes the period from the question. A refused `detailed_history` call points them to `history`. Cloud messages are unchanged.

The runner now repeats a fully refused call the way WinMon does and reports how often the retry is right. Refused reads of past activity that were right on the retry, over three runs:

| Model | Old message | New message |
|---|---|---|
| 2B | 0 of 17 | 3 of 15 |
| 4B | 11 of 20 | 8 of 14 |
| 9B | 4 of 14 | 4 of 13 |

No model sent `start` or `end` with either message. The samples are small, so this shows a slight gain for 2B at most.

### Training data, 2026-12-23

`ModelTrainingRows` writes three files from a fixed seed. These are the first counts; the second trained 2B below used more rows.

| File | Rows |
|---|---|
| `winmon-train.jsonl` | 1,500: 675 answers, 225 with missing data or a false premise, 390 first reads, 60 follow-up reads, 150 general questions |
| `winmon-train-50.jsonl` | 50 of those, for the trial run |
| `winmon-retries.jsonl` | 100 corrected retries, kept out of the main file |

- **Retries are separate.** Unsloth Studio's completion masking trains every assistant turn and has no setting for the last turn only. A retry row would therefore also teach the refused call. Use that file only with a trainer that can train the last turn alone.
- **Earlier calls are training targets too**, for the same reason. In the main file each one is the right read for its question, has the tool on offer, and is accepted by WinMon. Rows with missing data show the reading as one WinMon collected itself, so they do not teach a poor choice.
- WinMon replays an accepted `live_performance` call with `usage_period: session` added. The rows leave that out, so this is the one place they differ from what the app sends.
- No row covers WinMon's last round, where readings are present but no tool is offered. Unsloth would also train the call before it, which teaches calling a missing tool.
- Answers come from templates, not another model. Building a row fails if its answer has a number that is not in the reading, or if WinMon would refuse its call.
- A unit test sends every first-round question through the app and fails if keyword routing takes it or if a wording is close to a test question. Topics still overlap with the test set, because both cover the same reads.
- The rows were loaded and rendered with Unsloth's own code. Each prompt matched the one llama.cpp builds from the same messages, only assistant turns were trained, and the longest row is 3,830 tokens, so 8192 context leaves room.
- History is limited to about a fifth of the reads. A first version had 41%, which would have favoured that scope.
- The 81 answer templates repeat with new names and values, so watch for stiff, uniform wording after training.

### First trained 2B, 2026-12-23

All 1,500 rows, the settings in section 3, run with Unsloth's library from a script instead of Unsloth Desktop. It took 22 minutes and 14.0 GB of reserved GPU memory. The adapter was merged into the 16-bit base and converted with llama.cpp. Development questions, thinking off, current app code, three runs each:

| Model | Right reads (of 100) | Right to skip a read (of 20) | Right answers (of 71) | Answers with a number not in the reading |
|---|---|---|---|---|
| Stock 2B Q8_0 | 53–56 | 16–18 | 46–49 | 16–21 |
| Trained 2B Q8_0 | 83–85 | 19–20 | 53–56 | 0–2 |
| Trained 2B Q4_K_M | 74–80 | 20 | 58–59 | 0–3 |

- It does not pass. The final questions have not been run.
- **It denies values that are in the reading**, such as GPU temperature, fan speed and the CPU model, which stock 2B answered every time. The training rows caused this: rows with the reading inside the question, the form WinMon uses for keyword-routed questions, were mostly rows whose answer is missing. The next rows need both forms for both kinds of answer.
- The loss ended near 0.01, so the model has nearly memorized the 81 answer templates. More varied answers or a single epoch should help.
- Other failures: follow-up reads chosen from a first reading, "who" questions about disk and network use, and wordings that ask for two disks at once.
- Unsloth turns the frozen base into int8 on this GPU unless `UNSLOTH_LORA_BASE_INT8=0` is set. The Q4 file lost several points on reads.

### Second trained 2B, 2026-12-23

The rows were rebalanced and widened to 1,650: 720 answers, 240 missing, 400 first reads, 140 follow-ups and 150 general. Every kind of answer now uses both forms where the read is right for the question, and a unit test keeps rows with missing values between 10% and 40% of each form. Same settings, 21 minutes. Development questions, three runs each:

| Model | Right reads (of 100) | Right to skip a read (of 20) | Right answers (of 71) | Answers with a number not in the reading |
|---|---|---|---|---|
| Q8_0 | 86–88 | 20 | 65–69 | 0–1 |
| Q4_K_M | 80–82 | 20 | 68–70 | 0–1 |
| Q8_0 after one epoch | 85–88 | 20 | 61–67 | 1–2 |

- It still does not pass, so the final questions were not run.
- The false denials are gone. The second epoch helps answers and does not change reads.
- The added rows were chosen after reading development failures, without copying the questions. These scores are therefore less independent than the first ones.
- The remaining wrong reads are mostly unfamiliar wordings, spread over many scopes: app totals for a period read as system history, "signs in with me", a slowdown at a clock time, and a process ID made up for `sample_performance`. Section 5 calls for 4B at this point.

### Trained 4B, 2026-12-23

The same 1,650 rows and settings as the second 2B, with batch 1 and accumulation 16. It took 37 minutes and 12.9 GB of reserved GPU memory, 14.9 GB with other programs. Development questions, three runs each, with stock 4B scored again on the current app code:

| Model | File | Right reads (of 100) | Right to skip a read (of 20) | Right answers (of 71) | Answers with a number not in the reading |
|---|---|---|---|---|---|
| Stock 4B Q8_0 | 4.48 GB | 69 | 17 | 52–56 | 9–11 |
| Trained 4B Q8_0 | 4.48 GB | 91–92 | 20 | 67–69 | 0 |
| Trained 4B Q4_K_M | 2.74 GB | 91–92 | 20 | 68 | 0–1 |
| Trained 4B Q8_0 after one epoch | 4.48 GB | 92–94 | 20 | 63–66 | 0 |

- It does not pass, so the final questions were not run. The best single run is 94.
- Q4_K_M matches the Q8_0 totals here, unlike 2B. Its one flagged number was in `<tool_call>` text, not in an answer.
- `<tool_call>` text is back: 1 reply over three runs for Q8_0, 2 for Q4_K_M and 5 after one epoch.
- The wrong reads are now few and repeat. Eight questions failed in all three Q8_0 runs and account for 24 of its 26 wrong reads.
- **Section 7, problem 1:** both Q8_0 files asked `sample_performance` for the right app by name in every run, and WinMon refused it. Accepting `application` may therefore help them without new rows. Q4_K_M made up a process ID every time.
- **Section 7, problem 2:** still present, as in "Which programs wrote and read the most over the last 7 days?".
- **Section 7, problem 3:** not seen in 4B, which sent `local_time` for "today at 11:20". That still fails because it reads `history` and not the read the test expects.

### Watching an app by name, 2026-12-23

`sample_performance` now accepts `application`. WinMon finds the app's running processes when the watch starts, with the same name matching as `process_details`, and follows only those processes. If none is running it says so at once. The tool text no longer tells the model to look up a process ID first. Nothing was retrained. Development questions, three runs each:

| Model | Right reads before (of 100) | Right reads after |
|---|---|---|
| Trained 4B Q8_0 | 91–92 | 92–94 |
| Trained 4B Q8_0 after one epoch | 92–94 | 93–95 |
| Trained 4B Q4_K_M | 91–92 | 90–91 |
| Second trained 2B Q8_0 | 86–88 | 85–87 |

- "Find the busiest process and watch it for 10 seconds" went from failing every run to passing every run on all three 4B files. The test now accepts the app name for it.
- 2B still fails it, because it adds a `metric` the read does not take.
- "See what crashes the most, then check whether it is running" got worse on 4B: it passed all nine runs before and three of nine after. The models were trained on the old tool text, so new wording can move other reads. Regenerate the rows and retrain before judging small differences.
- No version reaches 95 in all three runs, so the final questions were not run.

### Second trained 4B, 2026-12-23

The tool instructions now say that which app used the most over a period, or how much one app used, needs `app_usage`, and that computer-wide peaks need `history`. Cloud models see this text too. The rows grew to 1,810: 720 answers, 240 missing, 520 first reads, 180 follow-ups and 150 general. The new ones cover app use over more periods, watching an app by name, Windows services by name and slowdowns at a clock time. The last two had no rows before. Training took 42 minutes and 14.1 GB of reserved GPU memory. Development questions, three runs each:

| Model | Right reads (of 100) | Right to skip a read (of 20) | Right answers (of 71) | Answers with a number not in the reading |
|---|---|---|---|---|
| First trained 4B Q8_0, new instructions | 93–94 | 20 | 67–69 | 0 |
| Second trained 4B Q8_0 | 96–98 | 20 | 67 | 0 |
| Second trained 4B Q4_K_M (2.74 GB) | 96–99 | 20 | 65–67 | 0 |
| Second trained 4B Q8_0 after one epoch | 96–98 | 20 | 68–69 | 0–1 |

Q8_0 and Q4_K_M both passed all three runs. The final questions were run once, on Q4_K_M because it is the smaller:

| Final questions | Score |
|---|---|
| Right reads | 61 of 66 (92%) |
| Right to skip a read | 10 of 10 |
| Right answers | 31 of 35 |
| Answers with a number not in the reading | 0 |

- **It does not pass.** The development scores were too high because the new rows were chosen from development failures.
- 66 questions are few: two more right reads would have passed. The result is close to the mark, not clearly under it.
- The new instructions alone did not raise the first 4B's score. The gain came from the rows.
- Wrong final reads: a broad "what stands out" question, a slow drive read as `slowdown`, one app's GPU use read as a ranking, a service read with `io` instead of the default metric, and a follow-up that named Discord, which was not in any reading.
- One final answer gave the computer's GPU load as one app's. The number was in the reading, so the grader does not count it as invented.
- Any further change to a model needs new final questions.

### Lessons learned, 2026-12-23

What worked:

- **Baseline first.** It showed that no stock model passed, not even 9B, and it exposed WinMon problems such as refusing a read over a stray period.
- **Rows in the exact request format the app sends.** Right reads on the development questions went from 69 for stock 4B to 96–99 for the second trained 4B.
- **Final questions kept back.** They showed 92% where the development questions showed 96–99%.

What went wrong:

- **Lopsided rows teach the wrong rule.** Most rows with the reading inside the question said the value was missing, so the first 2B denied values it could see. A unit test now checks the balance.
- **Choosing topics from development failures inflates development scores**, even when no question is copied.
- **Coverage was not checked before training.** Services by name and slowdowns at a clock time had no rows until the last round.
- **The final set was small.** With 66 read questions, two answers separated a pass from a miss.
- **The grader has blind spots.** It accepts a real number given to the wrong app. Its first version rejected correct sums.

Practical points:

- Settle the tool instructions before training. Changing them afterwards made one question worse on the trained 4B.
- Unsloth changes the base to int8 by default on this GPU and trains every assistant turn. Check both.
- The first 5 to 10 training steps are slow while Unsloth compiles. That is not a fault.
- Score every exported file. Q4_K_M lost several points on 2B and none on the last 4B's reads.

Before another round:

1. Try the current 4B in WinMon, to see whether its remaining mistakes matter in use.
2. Write at least 200 new final read questions, ideally from real use.
3. List every request type and check that each has enough rows.
4. Freeze the tool instructions, then train once.

### History averages, 2026-12-24

In use, the second trained 4B Q4_K_M said the CPU "averaged" a value that was one of the peaks. The reading had no average. Twelve answers to two CPU history questions, on the reading from that chat with a placeholder average of 6.4% added, thinking off:

| Reading and instructions | False average | Right average |
|---|---|---|
| Peaks labelled, short instruction, no average line | 4 | – |
| Peaks labelled, average line added | 0 | 12 |

- An instruction alone did not fix it. A labelled value in the reading did.
- Six of the 12 answers still credited WinMon, the top process at a later spike, with the highest peak. The rows have no reading where the first spike's processes are unavailable and a later spike's are not.
- The seven development questions tried on process and CPU history all passed. The rest were not rerun, so the scores above describe the earlier wording.
- The row generator already writes the new wording. The saved rows do not have it.

The GPU memory reading now lists the top apps, so `answer-060` and the matching rows expect the app's name instead of "unavailable". The scores above describe the earlier reading.

No model has been chosen. Record later scores and departures from this plan here.
