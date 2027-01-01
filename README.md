# IMM plugins

**English** · [中文](#imm-插件)

Optional plugins for [Integrated Mod Manager](https://github.com/uyujkk/Integrated_Mod_Manager) 5.1.0 and later. The manager works without them. A plugin is downloaded only when you install it on the **Plugins** page.

| Plugin | Version | What it does | Works with |
| --- | --- | --- | --- |
| [EFMI Mods to EFF](efmi-to-eff) | 0.4.0 | Converts Endfield's EFMI Mods for EFF | [Endfield Studio](https://github.com/Arborsm/Endfield-Studio) by Arborsm, AGPL-3.0 |

## Converting Endfield Mods

1. Open **Plugins** at the bottom of the side bar and install **EFMI Mods to EFF**.
2. Go to your Endfield repository and open **Convert** in the side bar. Tick the Mods and start. You can also right-click a single Mod and choose **Convert to EFF**. With manager 5.2.0, EFMI Mods on the **Online** page also have **Download and Convert to EFF**.
3. The first time you are asked whether Endfield Studio and its tools may be downloaded: about 330 MB, or about 100 MB when Blender 5.2 is installed already. They take 2 to 3 GB on disk. With manager 5.2.0, **Storage** in the settings shows what they take and can clear the data of the characters.
4. Look at the result in your EFF repository. It is not enabled by itself, and your EFMI Mod stays as it is.

The first conversion also reads the game's files, which took about 5 minutes on one computer. After that a Mod took less than two minutes. One Mod is converted at a time. You can leave the page meanwhile, but closing the manager stops the conversion.

### Converting again after an update

Mods that a version before 0.4.0 converted are marked **Can be renewed** on the **Convert** page (manager 5.2.0). Choose that filter, select all and press **Convert again and replace**. The folder, the names, keys and defaults of the switches, the values saved in the game and the pictures are kept, and the earlier version is backed up first. A Mod in use is replaced once the game is closed. Have a look at the result in the game.

Before you share a Mod that was converted by a version before 0.4.0, convert it again: its files hold folder paths of your PC, with your Windows user name in them.

### Options

| Option | When to use it |
| --- | --- |
| Highlights | Clothes shine too much |
| Fade when switching | Parts should fade in and out when they are switched |
| Compress textures on integrated graphics or CPU | On by default: leaves the graphics card alone, so Mods can be converted while the game runs. Turn it off to use the graphics card; conversions then wait until the game is closed (manager 5.2.0) |
| Cut-out parts | Cut-out or transparent edges look wrong |
| Shape sliders | The sliders do nothing |
| The game's own body | Two bodies show in one place |
| Colour switches | Colours are found that are none, or the conversion fails over them |
| Outfit switches | The conversion fails because of the switches; only the default look stays |
| Physics (experimental) | Not available for now: with some characters the game stops responding ([EFF issue 40](https://github.com/ssice-a/EFF/issues/40)) |

The first three apply to every conversion. Physics aside, the others are for Mods that fail or look wrong. When a conversion fails and the error points at an option, the page suggests it.

### What to expect

- A conversion may lose parts or switches. The result says so; have a look in the game as well.
- A folder that holds several separate Mods gives one result for each. This needs manager 5.1.1; with 5.1.0, put each Mod into a folder of its own first.
- Mods put together from modules are not supported yet. An add-on without its main part cannot be converted; the message names what is missing.
- Each switch of a converted Mod gets a key, and many of these are also the game's own keys in the open world. Click the switch on the manager's overlay with Alt held, or open a menu first.
- Converted Mods have no physics of their own for hair and cloth. The option for it is not available until the game no longer stops responding with some characters.
- EFF's author warns that using EFF may get an account banned. Try it with a second account first.

Something does not work? Open an [issue](https://github.com/uyujkk/Integrated_Mod_Manager_Plugins/issues) with the Mod's name and the text from **Copy the diagnosis**.

## What a plugin is

A folder with a `plugin.json` and a small program. The manager starts that program and reads its answers; it is never loaded into the manager. Every line the program writes is one JSON object.

| Call | Answer |
| --- | --- |
| `ask --data D` | `{"ready": true}`, or `{"ready": false, "question": "…"}` when something has to be downloaded first |
| `state --data D` | a result with `"modules": [{"name": "…", "version": "…", "newest": "…"}]`; `newest` only when there is a newer version, or none yet |
| `prepare --data D` | `{"progress": 40, "text": "…"}` …, then a result |
| `run --data D --mod M --game G --out O --library L [--several]` | the same, and a line may also have `"step": 3, "steps": 5` and `"log": "one key line"`; the result names the new Mod's `folder`. With `--several` it may name more than one, as `"mods": [{"name": "…", "folder": "…"}]` |
| `clean --data D` | a result |

A result is `{"result": "done" \| "partly" \| "failed", "text": "one plain sentence", "detail": "for a report"}`. `--language` is `zh-CN`, `en-US` or `ru-RU`. A plugin writes only into the folders it is given and the temporary folder. The manager ends the program to cancel.

With `mark`, the name of a file that every converted Mod holds, and `renew`, a version, the manager marks Mods made by an earlier version than that as worth converting again (manager 5.2.0).

An action in `plugin.json` may have `options`: each has an `id`, a `name`, a `text` and `choices`, the first of which is used unless the user picks another. `"repair": true` marks one that is only for Mods that fail or look wrong, `"advanced": true` one about how the plugin works, and `"unavailable": true` one that is shown but cannot be chosen for now; its `text` says why. `"besideGame": true` on a choice says that the plugin leaves the graphics card alone with it, so the manager need not wait for the game to be closed. `run` gets every other choice as `--option id=value`. A failed result may add `"output"`, the last lines of the program it calls, and `"hints"`, the choices that may help, as in `"shapes=bake switches=off"`.

## Newer versions of Endfield Studio

[tools.json](efmi-to-eff/tools.json) names the versions the plugin downloads, and which parts of their packages a conversion needs. Once a day a [workflow](.github/workflows/endfield-studio.yml) looks for a release of Endfield Studio that is at least a day old. When its arguments, its answers and the tools it wants are the same as before, the workflow points `tools.json` to it, and installed plugins fetch it before their next conversion. Otherwise it opens an issue. GitHub has no copy of the game, so no Mod is converted in this check.

A version that turns out to be worse is put on the `skip` list. The version in use is the one in `tools.json`; the **Convert** page shows it too. 1.8.1 is skipped: it stops the whole conversion when one part of a Mod has faulty mesh data, where other versions leave that part out ([Arborsm/Endfield-Studio#25](https://github.com/Arborsm/Endfield-Studio/issues/25)).

## Other authors' programs

A plugin may call another author's program. It downloads that from the author's own release, only the parts it needs, checks their SHA-256, and does not pass it on; none of its code is in this repository. The author, the address and the licence are named in `plugin.json` and shown in the manager.

---

# IMM 插件

[English](#imm-plugins) · **中文**

[集成化 Mod 管理器](https://github.com/uyujkk/Integrated_Mod_Manager) 5.1.0 及以上版本的可选插件。不装也能正常使用管理器；在“插件”页点了安装才会下载。

| 插件 | 版本 | 作用 | 配合使用 |
| --- | --- | --- | --- |
| [EFMI Mod 转 EFF](efmi-to-eff) | 0.4.0 | 把终末地的 EFMI Mod 转成 EFF 的 | Arborsm 的 [Endfield Studio](https://github.com/Arborsm/Endfield-Studio)，AGPL-3.0 |

## 转换终末地 Mod

1. 打开左侧栏底部的“插件”，安装“EFMI Mod 转 EFF”。
2. 切换到终末地仓库，打开左侧栏的“转换”，勾选 Mod 后开始。也可以右键一个 Mod，选“转换为 EFF”。管理器 5.2.0 起，在线页的 EFMI Mod 还可以直接“下载并转换为 EFF”。
3. 第一次会先问你是否下载 Endfield Studio 和配套工具，约 330 MB；电脑上已经装了 Blender 5.2 的话约 100 MB。装好后占用 2 到 3 GB。管理器 5.2.0 起，可以在设置的“存储空间”里查看占用并清理角色数据。
4. 到 EFF 仓库里看结果。转好的 Mod 默认不启用，原来的 EFMI Mod 不动。

第一次转换还要读取游戏文件，在一台电脑上用了约 5 分钟，之后每个 Mod 不到两分钟。一次只转一个，转换时可以离开这个页面，但退出管理器会停止转换。

### 更新后重新转换

0.4.0 之前的版本转换的 Mod，会在“转换”页标为“可更新”（管理器 5.2.0）。在筛选框选“可更新”，全选后点“重新转换并替换”。文件夹、开关的名称、按键和默认值、游戏里保存的参数和图片都会保留，旧版会先备份；正在使用的 Mod 等游戏退出后才替换。替换后请进游戏看一下效果。

分享用 0.4.0 之前的版本转换的 Mod 前，请先重新转换：旧版结果的文件里写有本机文件夹路径，其中包含 Windows 用户名。

### 转换选项

| 选项 | 什么时候用 |
| --- | --- |
| 高光处理 | 衣服反光太强 |
| 换装过渡动画 | 想让部件切换时渐隐渐显 |
| 使用核显/CPU 压缩贴图 | 默认开启：不占用独立显卡，游戏运行时也能转换。想用独立显卡时关闭，这时转换会等游戏退出（管理器 5.2.0） |
| 镂空处理 | 镂空或透明边缘显示不对 |
| 体型滑块 | 滑块没有作用 |
| 原版身体 | 同一个位置出现两个身体 |
| 颜色开关识别 | 多出了没用的颜色开关，或者因此转换失败 |
| 换装开关 | 开关导致转换失败；去掉后只保留默认外观 |
| 物理效果（实验） | 暂不可用：个别角色会导致游戏停止响应（[EFF issue 40](https://github.com/ssice-a/EFF/issues/40)） |

前三个对所有转换生效。除物理效果外，其余的只在转换失败或效果不对时使用。转换失败时，如果报错指向某个选项，页面会给出建议。

### 使用前了解

- 转换可能会少部件或开关，结果里会提示，也请进游戏看一下。
- 一个文件夹里有多个独立的 Mod 时，会分别转换。这需要管理器 5.1.1；用 5.1.0 的话，请先把它们放到各自的文件夹里。
- 由多个模块拼成的 Mod 暂不支持。只有扩展包、缺少主体的 Mod 转不了，提示里会写明缺少哪一部分。
- 转换后每个开关会分到一个按键，在大世界里很多和游戏自己的按键重复。可以按住 Alt 点管理器浮窗里的开关，或者先打开菜单再按。
- 转换后的 Mod 不带头发和衣服的物理效果。这个选项会让个别角色在加载时卡死游戏，解决之前不开放。
- EFF 的作者提醒，使用 EFF 可能导致封号，建议先用小号试。

遇到问题，可以提交 [issue](https://github.com/uyujkk/Integrated_Mod_Manager_Plugins/issues)，写上 Mod 名称，并附上“复制诊断信息”得到的内容。

## 插件怎么工作

每个插件是一个小程序，由管理器启动，不会加载进管理器，只写入管理器给的文件夹和临时文件夹。命令和返回格式见上面的英文部分。

插件会调用其他作者的程序：直接从作者的发布页下载，只取需要的部分，并核对 SHA-256，不转发文件，仓库里也没有对方的代码。作者、地址和许可证会显示在管理器里。

## Endfield Studio 的版本

[tools.json](efmi-to-eff/tools.json) 写明插件使用哪个版本。自动任务每天检查一次发布满一天的新版：命令参数、返回格式和需要的工具都没变，就换到新版，已安装的插件会在下次转换前更新；有变化就开 issue，由人来看。GitHub 上没有游戏文件，所以这个检查不会真的转换 Mod。

有问题的版本会放进跳过列表。正在使用的版本以 `tools.json` 为准，“转换”页也会显示。目前跳过了 1.8.1：Mod 里有一处网格数据有问题时，1.8.1 会停止整个转换，其他版本只跳过那一处（[Arborsm/Endfield-Studio#25](https://github.com/Arborsm/Endfield-Studio/issues/25)）。
