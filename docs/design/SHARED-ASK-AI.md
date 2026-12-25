# Shared Ask AI core

## Goal

Let other hosts build Ask AI on the same provider code as WinMon. Move the parts that do not depend on Windows, WPF or WinMon's readings into a portable package, and leave the read tool, readings, wording and presentation with each host.

## Boundary

`MonCore.Ai` is a plain `net10.0` library that depends only on `MonCore`. It holds:

- `AiPreferences`, `AiProvider`, `AiDataMode`, `AiEndpoint` and the provider names and loopback rules.
- `AiProviderClient`: model listing, request headers, status mapping, the bounded SSE reader, token usage, the Ollama non-streaming fallback and the local "rejects tools" retry.
- `AiChatRequest`: the host describes the system text, tools, earlier tool rounds and limits once, and `Body` formats Chat Completions or Anthropic Messages.
- `AiToolCallReader`: streamed tool calls from either protocol, bounded in count and size, with Claude's complete turn kept for exact replay.
- `AiChatHistory<TMessage>` with `IAiSavedMessage`, and `AiConversationContext` with `IAiContextMessage`. Hosts keep their own message records and annotations.
- `AiTokenUsage`, `AiRequestBudget`, `AiException` and `AiReplyOrigin`.

WinMon keeps `AiClient` as a thin adapter with its old signature. `AiDataTool` keeps the `read_winmon_data` and `draft_capture_rule` schemas, guidance, rejection text and argument parsing, and turns `AiToolCall` results into `AiDataCall`. Readings, intent routing, Credential Manager storage, charts, leads and every localized string stay in WinMon. Another host supplies its own tool declaration, readings, key storage and text.

## Landed

The shared files moved with their history. Wire formats, saved chat JSON and limits are unchanged; WinMon aliases `AiChatHistory` and `AiSavedChat` to the closed generic types so call sites stay the same. `MonCore.Tests.AssemblyBoundaryTests` now also checks `MonCore.Ai` for UI, Windows and native references, and `tools/New-SharedMonCorePackages.ps1` packs it with a `MonCore` dependency. `MonCore` grants `MonCore.Ai` internal access for `BoundedStream`.

## Departures

- No key-store interface. The shared client takes the key as a string and nothing shared reads stored keys, so each host keeps its own storage.
- `AiChatRequest.WithoutTools` carries the host's tool-less request for local servers that reject tools, because WinMon's fallback also drops the system text.
- Tool calls arrive as one update after the reply, so a host can validate them all before acting, as before.
- The Ask AI tests stay in `WinMon.Tests` and exercise the shared code through the WinMon adapters. A test now covers the local tool-rejection retry. The macOS app has not consumed the package yet.
