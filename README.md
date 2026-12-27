# IMM plugins

Optional plugins for [Integrated Mod Manager](https://github.com/uyujkk/Integrated_Mod_Manager). Nothing here is needed for the manager itself: a plugin is for the few who want it, and is downloaded only on their click.

| Plugin | What it does | Works with |
| --- | --- | --- |
| [efmi-to-eff](efmi-to-eff) | Makes Endfield's older EFMI Mods work in EFF | [Endfield Studio](https://github.com/Arborsm/Endfield-Studio) by Arborsm, AGPL-3.0 |

## What a plugin is

A folder with a `plugin.json` and a small program. The manager starts that program and reads its answers; it is never loaded into the manager. Every line the program writes is one JSON object.

| Call | Answer |
| --- | --- |
| `ask --data D` | `{"ready": true}`, or `{"ready": false, "question": "…"}` when something has to be downloaded first |
| `prepare --data D` | `{"progress": 40, "text": "…"}` …, then a result |
| `run --data D --mod M --game G --out O --library L` | the same; the result names the new Mod's `folder` |
| `clean --data D` | a result |

A result is `{"result": "done" \| "partly" \| "failed", "text": "one plain sentence", "detail": "for a report"}`. `--language` is `zh-CN`, `en-US` or `ru-RU`. A plugin writes only into the folders it is given and the temporary folder. The manager ends the program to cancel.

## Other authors' programs

A plugin may call another author's program. It downloads that from the author's own release, checks its SHA-256, and does not pass it on; none of its code is in this repository. The author, the address and the licence are named in `plugin.json` and shown in the manager.

---

# IMM 插件

[集成化 Mod 管理器](https://github.com/uyujkk/Integrated_Mod_Manager)的可选插件。不装也不影响使用；需要的人点一下才会下载。

- **efmi-to-eff**：让终末地的旧 EFMI Mod 也能在 EFF 里用。转换由 Arborsm 的 [Endfield Studio](https://github.com/Arborsm/Endfield-Studio)（AGPL-3.0）完成，插件只从作者的发布页下载并调用它。这个仓库里没有它的代码，也不转发它的文件。

每个插件是一个小程序，由管理器启动，不会加载进管理器。它只写入管理器给的文件夹和临时文件夹。
