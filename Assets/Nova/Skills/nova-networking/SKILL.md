---
name: nova-networking
description: 配置 Nova 网络传输、消息路由、回环测试、心跳和重连，接入项目服务端。
---

# Nova networking

Read the [network integration guide](../../Docs/15_网络与业务服务接入.md) and [protocol contract](../../Docs/32_网络协议合同与本地联调.md) before changing network APIs or connecting a game backend.

- Keep the framework protocol-neutral. Do not invent production message IDs, credentials, or a default login/heartbeat. Implement `INetworkSessionProtocol` in the host game, register it before `NetworkBootStep`, and use `PrepareAsync` for per-connection login/session restoration. Use `HeartbeatAsync` for the host's agreed heartbeat pair. Reauthentication must complete before Nova starts acknowledged-request replay.
- Both built-in codecs use a 12-byte little-endian length, message ID and sequence header. Keep the full frame within 4 MiB. `MessagePriority.High` only affects queued writes. Preserve FIFO within a priority and allow a waiting normal frame after four high-priority frames. Request timeout includes queueing. Canceled queued requests must never replay.
- `seq=0` is a push. A nonzero seq is a response and uses the original request seq. Some game protocols use different request and response IDs. Pass `expectedResponseMessageId` to `RequestAsync` whenever the mapping is known so both active and late responses are checked.
- Replaying a request requires an explicit idempotent opt-in and server-side deduplication. The replay queue is cleared by a matching response, caller cancellation, or explicit `ConnectionSupervisor.Stop()`. A successful socket write is not an acknowledgement. Timed-out callers do not receive the result of a later replay.
- Keep the replay queue bounded and set a retry maximum and TTL appropriate to the business operation. Never mark purchases, payments, rewards, or other side effects idempotent until the server contract provides a stable deduplication key and result behavior.
- Use `NetworkMode.Disabled` for offline scenes. It remains disconnected with echo disabled. Do not treat Loopback as a backend. Validate the project's JSON/Protobuf build capability before relying on it.
- For transport changes, test split headers, split bodies, multiple frames, reverse-order responses, malformed lengths, concurrent writes, close/reconnect, stale partial frames, heartbeat timeout and resource disposal. Run `Nova/AI/Self-Test Network` then verify a local TCP connection. Tests use localhost only and must not contact production hosts.
- Inspect Unity Console after script refresh. Record Editor tests separately from Android device, browser, CDN and real-backend results.

For local JSON TCP validation run `node --test Tools/NovaNetwork/server.test.mjs`, then `node Tools/NovaNetwork/server.mjs` and `Nova/AI/Test Local TCP Fixture`. Verify the second preparation, replay acknowledgement, unchanged revision and empty replay queue. Use dummy data only. The server binds to `127.0.0.1:17777`. Stop it after testing.

The menu-level in-memory fixture is `Editor/Build/NetworkSelfTest.cs`.
