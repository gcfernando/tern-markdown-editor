# AI connections

Open **Edit → Settings → AI connections** to see saved API, Copilot and MCP connections. Double-click a name or select its card and press **F2** to rename it. Other connection pickers show the new name. To remove a connection and its stored credential, choose **Delete** on its card, check the name, then choose **Yes, delete**. **Cancel** keeps it. If you delete the active connection, choose another before sending a request.

## Add an API connection

1. Choose **Manage AI connections**, then add a connection. The wizard initially selects the active connection’s service when available. Choose another from the alphabetical list if needed. Tern suggests an available name. If that name is already in use, it adds a number. For MCP, enter the actual server address. Successful validation fills the name from the server unless you have entered your own name.
2. On **Connect**, open **Advanced** to review the generation endpoint and model discovery URL. Tern fills the discovery URL from the selected service configuration. For a custom endpoint, enter its documented same-origin model-list URL if it has one. The standard request timeout is **300 seconds**. You can enter a different timeout for this connection.
3. Choose **Validate key** or **Check connection**, then open **Choose models**. The pickers use the model catalog returned by that connection. When the provider publishes role recommendations for models on your account, Tern uses those first. It can also reuse a previously verified role when the saved connections for the same service, destination and workspace agree and the current account still lists that model. Otherwise, Tern proposes a pair using reported text-generation support and input limits, or catalog order when those details are unavailable. A catalog containing only IDs gives Tern no quality or speed measurements. Review the selections, change either model or enter an exact model ID permitted by your account. **Use recommended pair** restores the proposed Fast and Smart models and returns Reasoning to **Provider default**. If discovery returned no eligible models, the wizard explains what to enter.
4. **Reasoning** starts at **Provider default**. Leave it there to use each model’s own default. To override it, choose a setting supported by both selected models. An existing connection keeps its saved choice while it is supported. Changing models can reset an unavailable choice to **Provider default**. Open **How it works** for details about the two model roles.
5. On **Large input**, review the suggested character limit and number of simultaneous parts. Tern derives a starting character limit from the available token budgets of the selected models. With native Ollama it checks model metadata, configured context and any reported active allocation. If no model budget is reported, the wizard identifies the connection default. **Use suggested limit** recalculates a saved override. You can enter your own limit. On **Review and save**, check the effective models, reasoning, addresses, timeout and request limits. Validate the connection, then save it. Validation uses synthetic input and can incur provider charges. Tern keeps the credential in Windows Credential Manager.

## Fix a connection or reasoning error

With **Custom** selected, **Validate reasoning** stays available, including after a successful check. If the field is empty or the value conflicts with the model's published options, clicking it shows the correction locally. Enter the suggested spelling exactly and click again. If there is no close match, choose a listed level or **Provider default**. **Next** stays disabled for a custom value until the current pair accepts it.

If the Copilot CLI exits with an error, try **Provider default** with an available model and validate the connection. If that also fails, go back to **Connect**, check the executable path and validate the token. Check the account's Copilot access and its token's Copilot Requests permission. For a provider rate limit, wait until the displayed retry time. On **Choose models**, select **Help with this error** directly below the validation message on the left. It opens a troubleshooting question in **Ask & learn**. Review it before asking your Help connection.

## Reasoning options by provider

Tern builds **Reasoning** from metadata reported by the selected connection and models. The same saved capability data supplies the display labels and the exact values sent to the provider. Opening the dropdown uses data already available on the device. With one dropdown, overrides must be supported by both selected models. When the connection omits reasoning metadata, keep **Provider default** or select **Custom**, enter the exact provider value, and choose **Validate reasoning** on this screen. Tern flags a value that conflicts with a published list as you type. **Next** becomes available after the check succeeds. Choosing **Provider default** or a listed level lets you continue immediately. The provider chooses each model’s normal behavior when that option is selected.

For example, with **OpenAI API**, choose **Validate key**, then **Choose models**. Tern matches your account IDs against the current public model guide. Open **Reasoning** to see the levels shared by your Fast and Smart selections. With **xAI (Grok)**, Tern reads the effort values supplied by the account catalog. If either selected model omits that information, you can still select **Custom** and use **Validate reasoning** to check an exact value from the provider.

For native Ollama connections, the explicit **Check connection** action also reads details for the selected or proposed Fast and Smart models, once per distinct model. After selecting another model, use **Read selected model details** to refresh its capabilities. Opening a saved connection uses its stored metadata. A later provider response can change the choices and labels displayed by Tern.

| Connection | Where the choices come from |
| --- | --- |
| OpenAI | The documented model-list response supplies account model IDs without an effort list. On explicit discovery with the standard endpoints, Tern also reads the public model guide. It matches published reasoning levels and role recommendations to model IDs available on the account. If the guide is unavailable, the account list still works. [OpenAI model guide](https://developers.openai.com/api/docs/models) [OpenAI List models](https://developers.openai.com/api/reference/resources/models/methods/list) |
| Anthropic (Claude) | The model’s advertised effort capabilities. [Claude Models API](https://platform.claude.com/docs/en/api/models/list) |
| Ollama | The native model-details response reports supported controls and their default. [Ollama thinking controls](https://docs.ollama.com/capabilities/thinking) |
| DeepSeek | Runtime metadata understood by the configured Chat Completions protocol. [DeepSeek thinking mode](https://api-docs.deepseek.com/guides/thinking_mode/) |
| Google Gemini | Runtime metadata for the selected OpenAI-compatible endpoint. [Gemini compatibility](https://ai.google.dev/gemini-api/docs/openai) |
| Mistral AI | Runtime capability metadata for the selected models. [Mistral reasoning](https://docs.mistral.ai/inference/conversations/reasoning) |
| Groq | Runtime capability metadata for the hosted models. [Groq reasoning](https://console.groq.com/docs/reasoning) |
| xAI (Grok) | A model entry can include `capabilities.reasoning_effort`. Tern uses the reported values. Leaving Provider default selected lets xAI apply the model’s own default. [xAI List models](https://docs.x.ai/developers/rest-api-reference/inference/models) |
| OpenRouter | The gateway can advertise supported efforts per model. [OpenRouter reasoning](https://openrouter.ai/docs/guides/best-practices/reasoning-tokens) |
| Together AI | Runtime capability metadata for the selected models and protocol. [Together reasoning](https://docs.together.ai/docs/reasoning-overview) |
| Fireworks AI | Available levels depend on the hosted model. [Fireworks Chat Completions](https://docs.fireworks.ai/api-reference/post-chatcompletions) |
| Cerebras | Runtime capability metadata for the selected models. [Cerebras Chat Completions](https://inference-docs.cerebras.ai/api-reference/chat-completions) |
| Perplexity | Runtime capability metadata for the configured Chat Completions endpoint. [Perplexity migration guide](https://docs.perplexity.ai/docs/agent-api/migrate-from-sonar/overview) |
| LM Studio | Tern uses the OpenAI-compatible chat endpoint. The native REST API has its own model settings. [LM Studio chat endpoint](https://lmstudio.ai/docs/developer/openai-compat/chat-completions) |
| Custom AI Connection | Choices come from metadata understood by the selected protocol. Use **Provider default** or validate a documented custom value when the catalog omits the options. |

GitHub Copilot uses the same searchable Fast and Smart fields, Reasoning dropdown and **Use recommended pair** action. Validate key reads the available models through the configured CLI. MCP connections provide tools and have no Fast or Smart model selection. [GitHub Copilot CLI](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-config-dir-reference) · [MCP tools](https://modelcontextprotocol.io/specification/2025-11-25/server/tools)

## Use automatic MCP method selection

Open **Edit → Connect with MCP**, select a server, and leave **Let Tern choose the best method** selected. Describe what you need and include any identifier or URL you already have. After you review the destination and consent, your selected AI compares the question with the server’s read-only method names, descriptions and expected inputs. Tern checks the arguments before running the method. The AI can use a result to choose a follow-up call. The Answer step shows which methods ran.

If the server omits its read-only annotation, choose the method by name. Tern shows the destination, method name and proposed arguments before the call. Choose **Run once** to send those values or **Cancel** to stop. Methods explicitly marked writable or destructive are excluded. **Reload methods** refreshes the catalog for the selected server.

The same setup instructions are available in **Learn Tern → Guides · offline**. In **Ask & learn**, try “How do I change the Fast model?” or “How do I delete a saved connection?”
