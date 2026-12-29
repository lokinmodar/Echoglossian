# Translation Engines Architecture And Flows

## Purpose

This document describes how Echoglossian translation engines are wired today, where the engine-specific behavior lives, and which parts must be updated together when a new engine is added.

The immediate target is Claude support, but the goal of this document is broader: keep engine work predictable, reviewable, and consistent.

## Core Principle

Echoglossian has one shared translation pipeline and many engine adapters.

The engine should only own:

- remote or local API client setup
- engine-specific request payload shape
- engine-specific response parsing
- engine-specific model catalog
- engine-specific configuration UI

The engine should not create a parallel translation service, a separate cache strategy, or a custom persistence path.

## Shared Runtime Flow

```mermaid
flowchart TD
    A[Config.ChosenTransEngine] --> B[TranslationService]
    B --> C[TranslatorFactory.Create]
    C --> D[Concrete ITranslator]
    D --> E[Translate or TranslateAsync]
    E --> F[Translated text]
    F --> G[Existing capture, cache, overlay, or native UI mutation path]
```

## Engine Integration Surface

When adding a new engine, update all of these surfaces together.

| Surface | Current owner | Why it matters |
| --- | --- | --- |
| Engine enum value | `GeneralHelpers/Utils.cs` | Persistent engine id and factory selection |
| Engine display list | `PluginUI/PluginUI.cs` | User-visible engine picker order |
| Per-language support | `LanguagesHandling/LanguageEngineSupport.cs` | Whether the engine appears for a chosen target language |
| Factory wiring | `Translators/TranslatorFactory.cs` | Runtime translator construction |
| Stable implementation map | `Translators/TranslatorEngineMap.cs` | Tests and non-instantiating checks |
| Prompt type | `GeneralHelpers/Utils.cs` | Prompt editor routing |
| Prompt storage | `PluginUI/Helpers/PromptTemplateManager.cs` | Prompt load/save/default behavior |
| Engine config fields | `Config.cs` | Persisted API key, model, prompt, toggle, endpoint |
| Engine UI panel | `PluginUI/EngineConfigUI/*.cs` | Settings UX and live model toggle |
| Model defaults | `Translators/<Engine>/*TextModelDefaults.cs` | Offline static fallback list |
| Live model manager | `Translators/<Engine>/*ModelManager.cs` | Optional runtime refresh |
| Translator implementation | `Translators/*Translator.cs` | Actual request and response handling |
| Resources | `Properties/Resources.resx` | Localized labels and warning text |
| Tests | `Echoglossian.Tests/*` | Factory coverage and engine-support verification |

## Current Engine Inventory

| Engine | Enum id | Translator | Model source | Prompt-aware | Live model list |
| --- | ---: | --- | --- | --- | --- |
| Google | 0 | `GoogleTranslator` | n/a | no | no |
| DeepL | 1 | `DeepLTranslator` | n/a | no | no |
| ChatGPT / OpenAI | 2 | `ChatGPTTranslator` | `OpenAITextModelDefaults` + `OpenAIModelManager` | yes | yes |
| YandexCloud | 3 | `YandexTranslator` | n/a | yes | no |
| GTranslate | 4 | `GTranslateTranslator` | n/a | no | no |
| DeepSeek | 5 | `DeepSeekTranslator` | `DeepSeekTextModelDefaults` + `DeepSeekModelManager` | yes | yes |
| Ollama | 6 | `OllamaTranslator` | `OllamaTextModelDefaults` + live local runtime | yes | yes |
| LibreTranslate | 7 | `LibreTranslateTranslator` | n/a | limited | no |
| Microsoft | 8 | `MicrosoftTranslator` | n/a | yes | no |
| Amazon | 9 | `AmazonTranslateTranslator` | n/a | yes | no |
| Gemini | 10 | `GeminiTranslator` | `GeminiTextModelDefaults` + `GeminiModelManager` | yes | yes |
| YandexPublic | 11 | `YandexPublicTranslator` | n/a | no | no |
| OpenRouter | 12 | `OpenRouterTranslator` | `OpenRouterTextModelDefaults` + `OpenRouterModelManager` | yes | yes |
| LmStudio | 13 | `LmStudioTranslator` | `LmStudioTextModelDefaults` + `LmStudioModelManager` | yes | yes |
| Claude | 14 | `ClaudeTranslator` | `ClaudeTextModelDefaults` + `ClaudeModelManager` | yes | yes |

## Engine Families

### LLM providers

`TranslationService` captures the effective model and dialogue settings for each request. Talk and BattleTalk retain up to three previous turns for 30 seconds of inactivity. A zero turn limit removes history while keeping the current speaker and available hints. A separate budget counts four UTF-8 bytes per estimated token in the serialized turn objects and their separating commas. Zero disables this budget. Selection stops at the first turn that does not fit, then restores chronological order. The same selection feeds the cache key, structured request and text prompt. No summarization request is needed.

| Engine | Client and endpoint | Structured dialogue contract |
| --- | --- | --- |
| ChatGPT | OpenAI .NET SDK, Chat Completions | The official `gpt-6.2-sol` route uses strict JSON schema output. Other supported routes request a translation function call. |
| DeepSeek | OpenAI .NET SDK, Chat Completions | The stable API receives `response_format.type=json_object` and the expected field names in the prompt. |
| OpenRouter | OpenAI .NET SDK, Chat Completions | The plug-in specifies the translation function and validates the returned arguments. Actual tool support depends on the route and model. |
| LM Studio | OpenAI .NET SDK, Chat Completions | The local server receives the response JSON schema. |
| Ollama | OpenAI .NET SDK, Chat Completions, with native `/api/generate` compatibility | Chat Completions receives a JSON schema in `response_format`. The native endpoint receives its schema in `format` and returns text in `response`. |
| Gemini | Google.GenAI SDK, `v1beta/models/{model}:generateContent` | `generationConfig` requests JSON with the response schema. The adapter reads the first candidate's visible text parts and skips thought parts. |
| Claude | Anthropic SDK, `/v1/messages` | The request selects the translation tool. The adapter extracts its `tool_use` input from the response content blocks. |

**Auto** keeps the existing capability negotiation. DeepSeek, OpenRouter and LM Studio can send a plain Chat Completions request over HTTP when the structured format is rejected or the structured result fails validation. Authentication failures, quota errors and timeouts terminate the request to avoid duplicate inference. **Structured** requires a valid structured result. **Plain text** goes directly to a text request. A response cached for one mode cannot satisfy another.

The reasoning effort preference belongs to a provider, endpoint and model. **Default** preserves the adapter's existing behavior. The capability catalog lists verified levels for ChatGPT, DeepSeek, Gemini and Claude. OpenRouter and Ollama require live evidence for the selected model. LM Studio has no verified effort control. Refreshing a model list cannot override a parameter rejection observed on the same route. Selecting an effort level never switches the model or routes traffic to a different provider.

### Non-LLM vendor translation engines

This family includes:

- Google
- DeepL
- Microsoft
- Amazon
- YandexCloud
- YandexPublic
- GTranslate
- LibreTranslate

They do not use model dropdowns, live model managers, or prompt-template editing in the same way as the LLM-backed engines.

For a Japanese, English, German or French game client, Dalamud supplies the source language. The translation service passes the captured provider code (`ja`, `en`, `de` or `fr`) to the effective engine. Google V2 detects the source at its dictionary endpoint. The other vendor adapters use the source in their request, and the LLM adapters use it in the prompt or structured input.

In DeepL settings, enable **Use API Key (recommended)** for both API Free and API Pro keys. The SDK selects the API Free endpoint for keys ending in `:fx`. With this setting off, the plugin uses its keyless JSON-RPC client. For Japanese, for example, the SDK sends `ja` and the keyless client sends `JA`.

```mermaid
flowchart TD
    A[Config fields: vendor-specific credentials and endpoint] --> B[Concrete non-LLM translator]
    B --> C[Vendor-specific request]
    C --> D[Vendor-specific response]
    D --> E[Normalized translated text]
```

## Speaker and line translation

When NPC name translation is enabled, Talk and BattleTalk submit the visible name and line together on a cache miss. This also applies to the debugger's explicit retranslation. On the LLM routes, the plugin reads `speaker_translated` and `text_translated` from the same completion and caches that response. With name translation disabled the speaker can still provide context, and only the translated line is applied.

Direct engines and plain-text LLM prompts use the existing numbered field format for the two strings. If a direct engine changes the separators, the plugin requests the line alone once. A Google V2 dictionary miss on the combined input also gets this recovery. If an LLM returns only a usable line, the original name stays visible.

## Dialogue Glossary Settings

The Translation Engines tab shows the dialogue glossary for direct LLM translation and optional Google review. Hiding the section preserves the saved path and preferences.

- For direct translation, the service selects matching terms for the current line and requested speaker. Opaque markers protect the line. Each marker must occur exactly once in the reply. The plugin substitutes the exact configured target, including any literal annotations in the file. The unmasked source, selected terms and glossary generation distinguish otherwise identical masked requests.
- Google review is off by default. For Talk and BattleTalk it accepts a fresh or reused Google draft only when the original line matches a glossary entry. A dedicated direct translation override takes precedence. The reviewer receives the original, draft and matching terms without prior turns. SQLite stores the Google draft. A usable review only changes the visible translation.
- The review has a five-second timeout. Failure, a missing target term or a changed glossary leaves the draft available for display. A failed review does not count as a successful cache entry. A later visit can retry without starting a request on every frame.

## Claude-Specific Notes

Claude uses Anthropic's Messages API rather than OpenAI-compatible chat completions.

The important differences are:

- endpoint: `POST /v1/messages`
- auth header: `x-api-key`
- required version header: `anthropic-version`
- model catalog endpoint: `GET /v1/models`
- response text lives in `content[]` blocks rather than `choices[0].message.content`

Because of that, Claude should not be bolted onto `ChatGPTTranslator`, `OpenRouterTranslator`, or `DeepSeekTranslator`.

It needs its own adapter even though the surrounding plugin architecture stays shared.

## Language Support Model

Engine visibility in the UI is gated by `LanguageEngineSupport`.

Two categories exist:

- vendor-listed engines with an explicit support table
- broad-coverage LLM engines without a fixed vendor translation-language table

Claude belongs in the second group today, alongside:

- ChatGPT
- DeepSeek
- Gemini
- OpenRouter
- Ollama
- LM Studio

That means Claude should be added to `BroadCoverageLlms`, which makes it available for every language entry after support normalization runs.

## Current Architectural Debt To Be Aware Of

These are not blockers for Claude, but they matter for future maintenance:

1. `TransEngines` is marked with `[Flags]`, but the values are sequential integers rather than bit flags.
2. Engine visibility in the UI depends on positional integer ids, so inserting an engine in the middle would break config compatibility and language support lists.
3. Prompt handling is not fully uniform across all existing LLM engines.
4. `PromptTemplateManager.GetPromptTypeForEngine` was index-coupled and easy to drift; new engine work should prefer enum-based routing.
5. The live model managers are not normalized behind a single interface; each engine currently owns its own refresh logic.

## Safe Rule For Future Engine Work

When adding or modifying an engine:

1. append the engine to the end of the enum and engine list instead of inserting it in the middle
2. update `LanguageEngineSupport` in the same change
3. keep the translator implementation narrow and engine-specific
4. reuse `TranslationService` and `ITranslator`
5. add or update a model defaults file even if live fetch exists
6. validate with build and tests after every engine-wide change

## Files To Read First For Engine Work

- `Config.cs`
- `GeneralHelpers/Utils.cs`
- `PluginUI/PluginUI.cs`
- `PluginUI/Tabs/TranslationEnginesTab.cs`
- `PluginUI/Helpers/PromptTemplateManager.cs`
- `PluginUI/Components/ModelDropdownUI.cs`
- `LanguagesHandling/LanguageEngineSupport.cs`
- `Translators/TranslatorFactory.cs`
- `Translators/TranslatorEngineMap.cs`
- `Translators/TranslationService.cs`
- `Translators/<Engine>/*`

## Future Backlog

For requested-but-not-yet-implemented engine candidates, see:

- [translation-engine-backlog.md](translation-engine-backlog.md)

For planned improvements specific to LLM-backed engines, including compact
prompting, surface-group engine routing, and optional short-lived dialogue
session context, see:

- [llm-translation-improvements-plan.md](llm-translation-improvements-plan.md)

## Governance Reminder

Development-time AI usage disclosure for official repository submissions is a
separate governance concern from runtime translation engines. See:

- [official-plugin-repo-ai-usage-disclosure.md](official-plugin-repo-ai-usage-disclosure.md)
