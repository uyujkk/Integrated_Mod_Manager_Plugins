# IMM plugins

Optional plugins for [Integrated Mod Manager](https://github.com/uyujkk/Integrated_Mod_Manager). Nothing here is needed for the manager itself: a plugin is for the few who want it, and is downloaded only on their click.

| Plugin | What it does | Works with |
| --- | --- | --- |
| [efmi-to-eff](efmi-to-eff) | Makes Endfield's older EFMI Mods work in EFF | [Endfield Studio](https://github.com/Arborsm/Endfield-Studio) by Arborsm, AGPL-3.0 |

## Converting Endfield Mods

Install **EFMI Mods to EFF** on the Plugins page. In the Endfield EFMI repository, right-click a Mod and choose **Convert to EFF**, or use **Batch** to select several Mods. The first conversion asks before downloading Endfield Studio and its tools. Allow about 330 MB for the download, or 100 MB when Blender 5.2 is installed already, and 2 to 3 GB on disk.

IMM processes one Mod at a time. Open **Downloads** to see progress, cancel a job or retry a failure. A batch skips names already present under the same character in the EFF repository. The right-click action can make another copy. The **Convert** page has the options for the conversion, among them the experimental use of the game's hair and cloth physics, and when one fails and the error points at an option, it suggests that. Check the converted Mod before enabling it, especially if the result mentions missing switches or parts.

## What a plugin is

A folder with a `plugin.json` and a small program. The manager starts that program and reads its answers; it is never loaded into the manager. Every line the program writes is one JSON object.

| Call | Answer |
| --- | --- |
| `ask --data D` | `{"ready": true}`, or `{"ready": false, "question": "…"}` when something has to be downloaded first |
| `state --data D` | a result with `"modules": [{"name": "…", "version": "…", "newest": "…"}]`; `newest` only when there is a newer version, or none yet |
| `prepare --data D` | `{"progress": 40, "text": "…"}` …, then a result |
| `run --data D --mod M --game G --out O --library L` | the same, and a line may also have `"step": 3, "steps": 5` and `"log": "one key line"`; the result names the new Mod's `folder` |
| `clean --data D` | a result |

A result is `{"result": "done" \| "partly" \| "failed", "text": "one plain sentence", "detail": "for a report"}`. `--language` is `zh-CN`, `en-US` or `ru-RU`. A plugin writes only into the folders it is given and the temporary folder. The manager ends the program to cancel.

An action in `plugin.json` may have `options`: each has an `id`, a `name`, a `text` and `choices`, the first of which is used unless the user picks another. `"repair": true` marks one that is only for Mods that fail or look wrong. `run` gets every other choice as `--option id=value`. A failed result may add `"output"`, the last lines of the program it calls, and `"hints"`, the choices that may help, as in `"shapes=bake switches=off"`.

## Newer versions of Endfield Studio

[tools.json](efmi-to-eff/tools.json) names the versions the plugin downloads, and which parts of their packages a conversion needs. Once a day a [workflow](.github/workflows/endfield-studio.yml) looks for a release of Endfield Studio that is at least a day old. When its arguments, its answers and the tools it wants are the same as before, the workflow points `tools.json` to it, and installed plugins fetch it before their next conversion. Otherwise it opens an issue. GitHub has no copy of the game, so no Mod is converted in this check.

## Other authors' programs

A plugin may call another author's program. It downloads that from the author's own release, only the parts it needs, checks their SHA-256, and does not pass it on; none of its code is in this repository. The author, the address and the licence are named in `plugin.json` and shown in the manager.

---

# IMM 插件

[集成化 Mod 管理器](https://github.com/uyujkk/Integrated_Mod_Manager)的可选插件。不装也不影响使用；需要的人点一下才会下载。

- **efmi-to-eff**：让终末地的旧 EFMI Mod 也能在 EFF 里用。转换由 Arborsm 的 [Endfield Studio](https://github.com/Arborsm/Endfield-Studio)（AGPL-3.0）完成，插件只从作者的发布页下载并调用它。这个仓库里没有它的代码，也不转发它的文件。

在“插件”页安装 **EFMI Mod 转 EFF**，回到终末地 EFMI 仓库，右键一个 Mod 选“转换为 EFF”，或点“批量”勾选多个 Mod。首次转换会先询问是否下载 Endfield Studio 和配套工具，下载量约 330 MB，电脑上已经装了 Blender 5.2 的话约 100 MB。装好后占用 2 到 3 GB。

管理器一次转换一个 Mod。打开“下载”可以查看进度、取消或重试。批量转换会跳过 EFF 仓库同一角色下的同名目录，右键单独转换可以另存一份。“转换”页可以调整转换选项，包括实验性的头发和布料物理；转换失败时，如果报错指向某个选项，页面会给出建议。转换结果默认不启用。如果提示缺少部件或开关，请先检查效果。

每个插件是一个小程序，由管理器启动，不会加载进管理器。它只写入管理器给的文件夹和临时文件夹。

[tools.json](efmi-to-eff/tools.json) 写着插件要下载哪些版本，以及只取安装包里的哪些部分。自动任务每天检查一次 Endfield Studio 的新版（发布满一天的）：命令参数、输出格式和需要的工具都没变，就指向新版，已装的插件会在下次转换前自动更新；有变化就开 issue，由人来看。GitHub 上没有游戏文件，所以这个检查不会真的转换 Mod。
