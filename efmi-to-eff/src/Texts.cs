namespace ImmPlugins.EfmiToEff;

/// <summary>What the user reads. Plain words only: the reasons in the converter's own words go into "detail", for reports.</summary>
internal sealed class Texts(string language)
{
    private readonly int _column = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? 0 : language.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? 2 : 1;

    private string Pick(string chinese, string english, string russian) => _column switch { 0 => chinese, 2 => russian, _ => english };

    /// <summary>Asked once, before the first byte.</summary>
    public string FirstTime(Version version, long bytes) => Pick(
        $"首次使用需下载约 {Tens(bytes)} MB，包括 Endfield Studio {version}（作者 Arborsm）及其所需工具。安装后占用 2 到 3 GB，其中大部分为从游戏读取的数据，可随时清理。后续有新版本时，将在转换前自动更新，每次约 70 MB。是否开始？",
        $"The first time, about {Tens(bytes)} MB have to be downloaded: Endfield Studio {version} by Arborsm and the tools it needs. It takes 2 to 3 GB afterwards, most of it read from the game, which can be cleaned up at any time. Newer versions are fetched before a conversion, about 70 MB each. Start now?",
        $"При первом использовании нужно скачать около {Tens(bytes)} МБ: Endfield Studio {version} автора Arborsm и нужные ей инструменты. После установки они займут 2–3 ГБ; большая часть прочитана из игры, её можно очистить в любое время. Новые версии загружаются перед преобразованием, около 70 МБ каждая. Начать?");

    private static long Tens(long bytes) => (bytes / 1_000_000 + 9) / 10 * 10;

    public string Cleaned(long bytes) => Pick($"清理完成，已释放 {Size(bytes)}", $"Done, {Size(bytes)} freed", $"Готово, освобождено {Size(bytes)}");

    public string NotCleaned => Pick("部分文件未能清理，可能正在转换", "Not everything could be removed; a conversion may be running", "Не всё удалось удалить; возможно, идёт преобразование");

    public string NoConnection => Pick("Endfield Studio 下载中断。请检查网络或代理后重试。", "The download of Endfield Studio was interrupted. Check the network or the proxy and try again.",
        "Загрузка Endfield Studio прервалась. Проверьте сеть или прокси и повторите попытку.");

    public string NotInstalled => Pick("Endfield Studio 安装失败", "Endfield Studio was not installed", "Endfield Studio не установлена");

    public string NoPhysics(Version now, Version first) => Pick($"物理效果需要 Endfield Studio {first} 或更高版本，当前为 {now}。请关闭此选项后重试。",
        $"Physics needs Endfield Studio {first} or later; this is {now}. Turn the option off and try again.", $"Для физики нужна Endfield Studio {first} или новее, сейчас {now}. Отключите этот параметр и повторите попытку.");

    public string Prepared => Pick("准备完成", "Ready", "Готово");

    public string Downloading => Pick("正在下载 Endfield Studio", "Downloading Endfield Studio", "Скачивается Endfield Studio");

    public string Updating => Pick("正在更新 Endfield Studio", "Updating Endfield Studio", "Обновляется Endfield Studio");

    public bool IsChinese => _column == 0;

    /// <summary>A few plain steps for the converter's many, from 0; see <see cref="ConversionProgress"/>.</summary>
    public string Step(int step, bool readsTheGame) => step switch
    {
        0 when readsTheGame => Pick("读取游戏资源（首次需要几分钟）", "Reading the game's files; the first time takes a few minutes", "Чтение файлов игры; в первый раз это займёт несколько минут"),
        0 => Pick("分析 Mod 内容", "Looking at the Mod", "Просмотр мода"),
        1 => Pick("加载角色原始模型", "Loading the character's own model", "Загрузка исходной модели персонажа"),
        2 => Pick("重建模型与骨骼绑定", "Rebuilding the meshes and their bones", "Восстановление моделей и костей"),
        3 => Pick("导出模型、贴图和开关", "Exporting meshes, textures and switches", "Экспорт моделей, текстур и переключателей"),
        _ => Pick("检查转换结果", "Checking the new Mod", "Проверка нового мода")
    };

    public string LogCharacter(string name) => Pick($"识别角色：{name}", $"Character: {name}", $"Персонаж: {name}");

    public string LogMesh(string name, string triangles) => Pick($"模型 {name}：{triangles} 个三角面", $"Mesh {name}: {triangles} triangles", $"Модель {name}: треугольников {triangles}");

    public string LogExported(string meshes, string materials, string textures)
        => Pick($"已导出 {meshes} 个模型、{materials} 个材质、{textures} 张贴图", $"Exported {meshes} meshes, {materials} materials, {textures} textures", $"Экспортировано: моделей {meshes}, материалов {materials}, текстур {textures}");

    public string LogUnmapped(string names) => Pick($"未匹配的开关：{names}", $"Switches without a match: {names}", $"Переключатели без соответствия: {names}");

    public string LogAudit(string bones, string errors, string warnings)
        => Pick($"已检查 {bones} 组骨骼：{errors} 个错误，{warnings} 个警告", $"Checked {bones} bone groups: {errors} errors, {warnings} warnings", $"Проверено групп костей: {bones}; ошибок {errors}, предупреждений {warnings}");

    public string LogHealth(int meshes, int textures, int switches, bool physics)
        => Pick($"转换结果：{meshes} 个模型、{textures} 张贴图、{switches} 个开关{(physics ? "，包含物理效果" : string.Empty)}", $"The new Mod: {meshes} meshes, {textures} textures, {switches} switches{(physics ? ", with physics" : string.Empty)}", $"Новый мод: моделей {meshes}, текстур {textures}, переключателей {switches}{(physics ? ", с физикой" : string.Empty)}");

    public string YourOwn => Pick("使用本机已安装的版本", "the one on this PC", "установленный на этом ПК");

    public string Done => Pick("转换完成", "Converted", "Преобразован");

    public string Partly(int switches, int parts)
    {
        string lost = string.Join(Pick("、", " and ", " и "), new[]
        {
            switches > 0 ? Pick($"{switches} 个换装开关", $"{switches} outfit switch(es)", $"переключатели ({switches})") : null,
            parts > 0 ? Pick($"{parts} 个部件", $"{parts} part(s)", $"части ({parts})") : null
        }.Where(text => text is not null));
        return Pick($"转换完成，但缺少 {lost}", $"Converted, but without {lost}", $"Преобразован, но не сохранились: {lost}");
    }

    public string NoSwitches => Pick("转换完成，但未保留换装开关", "Converted, but its outfit switches were not kept", "Преобразован, но переключатели не сохранились");

    public string Unsure => Pick("转换完成，但无法确认是否完整，请在使用前检查", "Converted, but whether anything is missing is not known; check it before use", "Преобразован, но неизвестно, всё ли сохранилось; сначала проверьте");

    /// <summary>Added to the result when <see cref="LocalPaths"/> could not take every path out.</summary>
    public string NamesFolders(string result) => Pick($"{result}；文件中可能仍包含本机文件夹路径，分享前请注意", $"{result}; its files may still name folders of this PC, so take care before sharing it",
        $"{result}; в файлах могли остаться пути к папкам этого ПК, учтите это, прежде чем делиться модом");

    public string NoModel => Pick("无法转换：此 Mod 不包含 EFMI 模型", "This Mod cannot be converted: it has no EFMI model", "Этот мод нельзя преобразовать: в нём нет модели EFMI");

    public string Modular => Pick("无法转换：暂不支持由多个模块组成的 Mod", "This Mod cannot be converted: it is put together from several modules, which is not supported yet",
        "Этот мод нельзя преобразовать: он собран из нескольких модулей, это пока не поддерживается");

    public string Separate(IEnumerable<string> names)
    {
        string list = string.Join(IsChinese ? "、" : ", ", names);
        return Pick($"无法转换：此文件夹包含多个独立的 Mod（{list}）。请分别放入单独的文件夹后再转换", $"This folder cannot be converted: it holds several Mods ({list}). Put each into a folder of its own first",
            $"Эту папку нельзя преобразовать: в ней несколько модов ({list}). Сначала разложите их по отдельным папкам");
    }

    public string AddOn(string part) => Pick($"无法转换：此 Mod 是扩展包，缺少主体部分（{part}）", $"This Mod cannot be converted: it is an add-on, and the part it belongs to is missing ({part})",
        $"Этот мод нельзя преобразовать: это дополнение, а основной части нет ({part})");

    public string Unreadable => Pick("无法转换：无法从此 Mod 中还原模型", "This Mod cannot be converted: no model could be rebuilt from it", "Этот мод нельзя преобразовать: не удалось восстановить из него модель");

    public string Several(int done, int all) => Pick($"已转换 {done} 个 Mod，共 {all} 个", $"{done} of {all} Mods converted", $"Преобразовано модов: {done} из {all}");

    public string Named(string name, string text) => Pick($"{name}：{text}", $"{name}: {text}", $"{name}: {text}");

    public string Of(int number, int all, string step) => $"({number}/{all}) {step}";

    public string Failed => Pick("此 Mod 转换失败", "This Mod was not converted", "Этот мод не преобразован");

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1048576 => $"{Math.Round(bytes / 1024.0)} KB",
        _ => $"{Math.Round(bytes / 1048576.0)} MB"
    };
}
