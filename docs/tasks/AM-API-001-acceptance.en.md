# Advanced Medicine API `preview.1` acceptance

[Русский](AM-API-001-acceptance.md)

The Release DLL tested on November 28, 2026 ran on ZED ZONE build `26956485`, Unity `2023.1.18f1`, and an AMD Ryzen 5 2600X. Its SHA-256 was `da53f1f1d7d99097c6d80960e164d15d040971a09c602f8f35d964783fae9a88`.

- The 27 automated tests and 18 stock single-player game scenarios passed, along with targeted LAN treatment, native LAN treatment, and recovery after restarting both processes.
- The existing optional and strict consumers loaded and read health without recompilation. The registry tests covered health reads, batches, search, NPC unload and reload, and world changes.
- Offline and LAN API treatment checks covered persisted effects and charges, save failure, bounded queues, duplicate submission, and receipt recovery.

| Measurement | Single-player | LAN |
| --- | ---: | ---: |
| Confirmed treatments in the series | 32 | 16 |
| P95 time from submission to first receipt | 17.9 ms | 49.5 ms |
| P95 time from submission to final receipt | 763 ms | 4,771 ms |
| Native `.game` write on the main thread | 310 ms (p95, 32 writes) | 33.6 ms (max, 2 writes) |
| Save work in each save's heaviest frame | 455 ms (p95, 32 saves) | 131.2 ms (max, 2 saves) |
| P95 `ListPatients` | 1.6 µs | 1.8 µs |
| P95 `GetMany(128)` | 9.9 µs | 11.4 µs |

The registry workload ran 40,000 calls per method across four workers. The game ran without rendering at a target of 60 FPS. LAN registry and frame measurements came from a separate two-operation run on the same DLL. The 16-operation run matched every guest receipt to the host's operation ID and revision. Subsequent extended runs varied as the native NPC fixture's state changed. Sustained LAN load verification remains open, and native world saving remains a bottleneck.

The original-language [acceptance notes](AM-API-001-acceptance.md) include the harness commands and test profile. [Integration guide](AM-API-001-preview.en.md) · [V1 reference](AM-API-001-reference.en.md)
