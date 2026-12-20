# Ask AI local providers

The provider picker lists **Cloud** first with OpenAI and Claude, then **Local** with Ollama, LM Studio, Jan, Unsloth Desktop, and llama.cpp. The headings are non-selectable, and the picker restores the saved provider. Ollama remains the initial selection for new settings.

Each local provider has an official setup link and a short hint. Jan and llama.cpp prefill a loopback address with an editable port and support optional keys. Unsloth Desktop asks for the address and a key from its API settings. Its server URL can be pasted with or without `/v1`.

The three providers reuse OpenAI-compatible model discovery, streaming, and client-side data tools. The local HTTP client connects to a literal loopback address with redirects and proxy use disabled. Model discovery checks connectivity and authentication. Data-tool support depends on the loaded model and its template.

WinMon remembers the address, model, and data permission for each provider. Existing settings retain the last local connection through their original fields. Local key values use the same Windows Credential Manager storage and save rollback as cloud keys. A local key is associated with its normalized address so it cannot be reused automatically at a changed endpoint.

The implementation follows the grouped picker and setup design. The llama.cpp preset uses port 9931 as an editable example. The Unsloth address starts blank because the runner reports its active port.

The picker uses larger headings with indented provider rows. Each heading describes where WinMon connects, and the Cloud description mentions possible API charges before provider selection.
