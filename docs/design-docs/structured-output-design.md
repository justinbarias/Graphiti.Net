# Structured output design

Status: approved for the build, 2026-11-29. The maintainer decided seven points on 2026-11-29 (decision D57), and the public names are part of them.
This design closes debt T33. It amends decision D17 and the section "The chat adapter" of [the public surface design](public-surface-design.md).

## Problem

Version `0.1.0-preview.1` asks the model for JSON in the weakest way that upstream has.
The chat adapter sets `ChatResponseFormat.Json` and puts the schema of the reply in the prompt text. The API then promises JSON, and it promises no shape.
A small model returns a wrong shape for some calls. The caller validates the reply, and the call fails with `ValidationException`.

| Measurement, `gpt-6-luna`, plan 0005 task 4 | Result |
| --- | --- |
| The default adapter, 14 trial runs of five sections | 6 runs failed |
| The example class `StructuredOutputChatClient` (schema in the request, not strict), 17 trial runs | 1 run failed |
| The same class, a full ingestion | 2 failures in about 1,150 `resolve_edge` calls. Each failure stopped the command. |

Upstream 0.32.0 does not have this weakness in its main clients:

| Upstream client | How it asks for the shape |
| --- | --- |
| `OpenAIClient`, the default of `Graphiti` | `responses.parse` with the pydantic model. No schema text in the prompt. |
| `AzureOpenAILLMClient` | `responses.parse` or `beta.chat.completions.parse` |
| `OpenAIGenericClient` | `response_format` of the type `json_schema`, not strict, by default. `json_object` with the schema text is the fallback mode. |
| `GeminiClient` | `response_schema` |
| `AnthropicClient` | A forced tool call with the schema |
| The base class `LLMClient`, which the port follows (D17) | JSON mode and the schema text |

Upstream's OpenAI clients also validate the reply inside the client. For an error they add a user message with the error text and call the model again, at most 2 more times (`openai_base_client.py:299`).
The port has no such step. So a Python user on OpenAI gets a schema and a second try, and a user of the package gets neither.

## Decisions of the maintainer

| # | Question | Decision on 2026-11-29 |
| --- | --- | --- |
| 1 | How does the adapter send the schema by default? | As native structured output. An option turns it back to JSON mode. The judge keeps JSON mode. |
| 2 | Does the prompt keep the schema text in the native mode? | No, as upstream's OpenAI and generic clients. |
| 3 | Does the adapter validate the reply and ask again? | Yes. At most 2 more calls, with the error text, as upstream's OpenAI client. Only in the native mode. |
| 4 | Is a strict mode part of this change? | No. It gets its own debt row (T35). |
| 5 | Which second provider does the build measure? | Anthropic, through the `IChatClient` of the official `Anthropic` package. The model is `claude-haiku-5-5`. The host is a scratch project outside the repository, so the repository gains no provider reference. |
| 6 | Are the three public names approved? | Yes: `StructuredOutputMode`, `LlmOptions.StructuredOutput`, `LlmOptions.MaxValidationRetries`. |
| 7 | Does the adapter strip a markdown code fence from the reply? | Yes, in both modes, as upstream's generic client. This answers open question 8 of the public surface design. |

## Design

### Two modes

The adapter gets a mode. The mode decides three things.

| | `JsonSchema`, the new default | `JsonObject`, the behavior of preview.1 |
| --- | --- | --- |
| `ChatOptions.ResponseFormat` for a call with a response model | `ChatResponseFormat.ForJsonSchema(schema, name)` | `ChatResponseFormat.Json` |
| Schema text at the end of the prompt | No | Yes |
| Validation of the reply, with at most 2 more calls | Yes | No |
| A call with no response model | `ChatResponseFormat.Json`, as now | `ChatResponseFormat.Json` |
| Covered by the judge | No. End-to-end and adapter tests only. | Yes. This is the contract of D17. |

`JsonObject` is byte for byte the path of today. The judge host builds the adapter with this mode, so no golden file changes.

### Public surface

Two members on `LlmOptions`, and one enum. Each name waits for the approval of the maintainer.

```csharp
public enum StructuredOutputMode
{
    JsonSchema,
    JsonObject,
}

public sealed class LlmOptions
{
    public StructuredOutputMode StructuredOutput { get; set; } = StructuredOutputMode.JsonSchema;

    public int MaxValidationRetries { get; set; } = 2;
}
```

- The enum has the names of upstream's `StructuredOutputMode` literal (`json_schema`, `json_object`).
- `MaxValidationRetries` is upstream's class constant `MAX_RETRIES` as an option. The value 0 turns the step off. A negative value throws `ArgumentOutOfRangeException` when the options are read.
- `ModelCallInfo` does not change. `ResponseSchema` stays, so a host class that sets the schema itself keeps working.
- The internal constructor of `ChatClientLlmClient` gets two parameters with the defaults `JsonObject` and 0. Only the registration of `AddGraphiti` passes the options. So each existing test and the judge host keep the old path with no edit.

### The request in the `JsonSchema` mode

`ChatClientLlmClient.GenerateResponseAsync` already overrides the base method to set the prompt name. In the `JsonSchema` mode it does the steps of the base method itself, in the same order, and leaves out one step:

1. `ApplyAttributeExtractionPreamble`.
2. No schema text. This is the step that the mode leaves out.
3. The language instruction on the first message.
4. `CleanInput` on each message.
5. The span `llm.generate` with the same attributes.
6. The cache read, with the same key.
7. The call, inside the validation loop of the next section.
8. The cache write.

The ported file `Core/LlmClient/Client.cs` does not change. Upstream's generic client is the model for this shape: it replaces `generate_response` and calls the shared retry method.

The schema is `responseModel.ModelJsonSchema`, the same value that `ModelCallInfo.ResponseSchema` holds as text. The adapter sends it as it is, with `$defs`, and not strict.
The schema name is the Python name of the model. A provider can limit the name (OpenAI: letters, digits, `_`, and `-`, at most 64 characters). The name of a custom type comes from the host, so the adapter replaces each other character with `_` and cuts the name to 64 characters.

### Validation and the second try

The caller validates the reply today, after the client returns. In the `JsonSchema` mode the adapter validates first, so that it can ask again.

- `IResponseModel` gets one internal member: `void Validate(OrderedDictionary<string, object?> reply)`. A built-in model calls its `ModelValidate`. A custom type calls the validation of its `GraphTypeDescriptor`. The method throws `ValidationException` and returns nothing, so the caller still validates and builds its own object. The reply is validated two times, which costs no model call.
- The loop, as `openai_base_client.py:299`:

```text
tries = 0
loop:
    reply = GenerateResponseWithRetryAsync(messages, ...)     # the 4 attempts of the base class, as now
    try: responseModel.Validate(reply); return reply
    catch ValidationException e:
        if tries == MaxValidationRetries: throw
        tries += 1
        messages.Add(user: error text of e)
```

- The error text is upstream's sentence, with the .NET type name (decision D50): `The previous response attempt was invalid. Error type: ValidationException. Error details: <message>. Please try again with a valid response, ensuring the output matches the expected format and constraints.`
- The loop catches `ValidationException` only. Upstream catches each exception here. In the port, the base retry already covers text that is not JSON, an empty reply, a rate limit, and a server error, and a refusal is never retried.
- The token tracker records each reply, as now. The span gets one attribute, `llm.validation_retries`, with the count.
- The cache holds only a reply that passed the validation.
- The largest number of model calls for one request is 4 attempts for each of 3 tries. That is 12 calls, and only if each call fails in the worst way.

### The code fence

Before the adapter parses the reply as JSON, it removes a markdown code fence, in both modes. The step is a port of `_strip_code_fences` in upstream's `openai_generic_client.py`, with the same two patterns:

1. Trim the text.
2. If the text starts with three backticks, remove the first pattern below, and then the second.
3. Trim the text again.

````text
^```[a-zA-Z0-9_-]*[ \t]*\r?\n?
\r?\n?```[ \t]*$
````

A reply with no fence does not change, so no judge case changes.

### The quickstart

`examples/Quickstart` deletes `StructuredOutputChatClient` and its registration. The example then shows the default path of the package, which is what a new user gets.

## What does not change

- The judge: 1,999 cases, the same golden files, the same host code.
- The prompts, the response models, and the schema writer.
- The embedding adapter, the reranker, and the driver.
- A host that set its own schema through `GraphitiModelCall.Current`: its class sets the same format again.

## Risks

| Risk | Effect | Answer |
| --- | --- | --- |
| A chat client ignores a schema in `ChatOptions.ResponseFormat` and reports no error | The model gets no shape at all, because the prompt has no schema text. Each call fails the validation, and the retries cost model calls. | The package README and the option text say: set `JsonObject` for such a provider. Anthropic does not test this risk, because its client sends the schema. A local model stays unmeasured, and the README says so. |
| A provider rejects the schema of a model, for example for a keyword | The call fails with the provider exception at the first use of that model. | The same option. The build sends each built-in schema to OpenAI and to Anthropic one time and records the result. |
| No oracle for the new path | A wrong result has no golden file | Adapter tests with a scripted chat client give exact requests. The end-to-end run and the trial runs give the rates. |
| The numbers above were measured with the schema text in the prompt | The rate without the text is not known | The build repeats the trial runs before the decision to release. |
| The second try hides a prompt that is weak | Slow and costly calls with no visible error | The span attribute and one log line at warning level for each retry |
| The default differs from preview.1 | A host on a provider with no schema support breaks at the upgrade | The release notes name the option. A preview version allows the change. |

## Acceptance evidence for the build

1. Adapter tests in `tests/Port.Evaluation`, with `ScriptedChatClient`:
   - `JsonSchema` mode: the format holds the schema and the name, and the last message has no schema text.
   - `JsonObject` mode: the request is equal to the request of today. The existing test `ModelAdapterChatTests` stays as it is.
   - A reply with a wrong shape, then a right one: 2 calls, the second with one more user message that holds the exact error text.
   - Three wrong replies: 3 calls, then `ValidationException`. With `MaxValidationRetries` of 0: 1 call.
   - A cancel during the second try ends the call.
   - A schema name with a space and with 80 characters.
   - A reply in a fence with the language `json`, in a fence with no language, and with no fence: the same parsed result, in both modes.
2. `PublicSurfaceTests`: the list gains the enum and the two properties, and nothing else.
3. `scripts/check.sh --test`: the judge passes with 1,999 of 1,999 and no changed golden file.
4. With the approval of the maintainer for the cost: the trial of plan 0005 task 4 again (five sections, `gpt-6-luna`, 17 runs) with the default options and no example class, in a group id of its own. The report gives the failed runs and the count of validation retries.
5. With the approval of the maintainer for the cost: the measurement on Anthropic (see the next section).
6. One adversarial review of the diff before the push.

### The measurement on Anthropic

The facts below come from the source of the `Anthropic` package (`AnthropicClientExtensions.cs`, read on 2026-11-29).

- `AnthropicClient.AsIChatClient(defaultModelId, defaultMaxOutputTokens)` gives the `IChatClient`.
- A `ChatResponseFormat` with a schema becomes the native `output_config.format` of the Messages API. The client first changes the schema: it removes the keywords that the API does not accept, and it sets `additionalProperties` to false.
- A `ChatResponseFormat.Json` with no schema is ignored. In `JsonObject` mode, an Anthropic model thus gets the shape only from the schema text in the prompt.

The measurement has three parts:

1. Each built-in schema goes to Anthropic one time in `JsonSchema` mode. The API does not accept a recursive schema, so this part finds each response model that the provider rejects.
2. The trial of five sections in `JsonSchema` mode. The report gives the failed runs and the count of validation retries.
3. The same trial in `JsonObject` mode. This part measures the path where the provider has no JSON mode, and it shows how often the code fence strip of decision 7 acts.

Conditions of the run:

- `Llm.Temperature` stays null, because the current Claude models reject a temperature that is not the default.
- The thinking of the model uses output tokens. The report gives each call that stops at `Llm.MaxTokens` (16384).
- The key is `ANTHROPIC_API_KEY` in the git-ignored `.env` file.
- The embedding model stays the OpenAI one, because Anthropic has no embedding API.

## Open points

| # | Point | Owner |
| --- | --- | --- |
| 1 | Each paid run needs an approval: the trial on OpenAI and the three parts of the measurement on Anthropic. | Maintainer |
| 2 | The full ingestion as evidence costs about 0.50 to 0.70 USD and about 30 minutes. The trial of five sections is much less. | Maintainer |

## Out of scope

- Strict mode (debt T35): a rewrite of each schema for OpenAI's strict subset, and a test for each response model.
- A provider package or a reference to one. The adapter still knows only `Microsoft.Extensions.AI.Abstractions`.
- A fallback from `JsonSchema` to `JsonObject` at run time. A silent fallback hides the provider error, so the host chooses the mode.
