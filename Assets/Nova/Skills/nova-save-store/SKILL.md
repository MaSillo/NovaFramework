---
name: nova-save-store
description: 设计和迁移版本化本地存档，处理备份恢复、账号隔离和 WebGL 保存确认。
---

# Nova local saves

After `DataBootStep`, resolve `Nova.Framework.Data.ISaveStore` from a later boot step's context or from `GameBootstrap.Services` in runtime code. `PlayerStore.Commit()` dispatches a refresh event and `Reset()` clears selected in-memory parts. Neither performs disk I/O.

- Map the intended fields to a plain `[Serializable]` class compatible with `JsonUtility`. Use a stable account key and a slot such as `"campaign"`. Keep guest and authenticated IDs distinct. Stop pending saves for the outgoing account before changing players.
- Define one `SaveSchema<T>(version, validate)` per slot. Check mandatory fields and ranges because Unity can silently default missing fields. Supply each adjacent upgrade as `.MigrateFrom(n, json => nextJson)`. Keep callbacks pure since both loading and saving can run migrations.
- Call `var result = saves.Load(account, slot, schema)`. Create defaults only when `!result.Found`. Otherwise apply `result.Value`, surface `FromBackup` as recovery and compare `SourceVersion` with `schema.Version` to detect migration.
- Use `saves.Save(account, slot, schema, snapshot)` at explicit checkpoints. Loading leaves both files unchanged. On an unsupported version, missing migration, invalid data or I/O failure, preserve the files and report the problem. Keep unsaved state available for a retry.
- Treat the local file as plaintext. SHA-256 detects corruption and slot mixups. Authoritative purchases, credentials and secrets require separate handling.

## Confirm WebGL checkpoints

With the default `LocalSaveStore`, `Save` writes the virtual file and requests an explicit IndexedDB sync. Immediately call `await LocalSaveStore.WaitForSaveAsync();` before showing success. This static API tracks the latest sync across slots, so capture it before any unrelated save or await. It completes immediately outside the WebGL Player.

Disable the action while waiting. If `Save` threw, handle the file or validation error first. If only the browser commit failed, keep the settled state. On each user-requested retry, only call `await LocalSaveStore.WaitForSaveAsync(retry: true);`. Do not repeat settlement, grant rewards again or rewrite the snapshot. Test two confirmed saves followed by reopening the same URL, and verify that retrying a failed commit leaves rewards and clear counts unchanged.

See [the migration example and file rules](../../Docs/23_版本化存档.md) for code, error handling and platform limits. For a new format, test old DTOs, rejected migrations, a corrupt primary followed by another save, and account switches in an isolated `new LocalSaveStore(tempRoot)`. Run your game-specific save tests. Verify persistence after process restart on each target platform.
