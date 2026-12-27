namespace NexoConverter.Core;

/// <summary>
/// Bilingual (Vietnamese / English) texts of the pack checker and the server log analyzer. Core has no UI language
/// of its own: callers pass "vi" or "en" (the app passes its current language, the CLI takes --lang).
/// </summary>
public static class DiagText
{
    public static string Get(string lang, string key) =>
        Texts.TryGetValue(key, out var t) ? (lang == "en" ? t.En : t.Vi) : key;

    public static string Format(string lang, string key, IReadOnlyList<string> args)
    {
        var s = Get(lang, key);
        try { return string.Format(s, args.Cast<object>().ToArray()); }
        catch (FormatException) { return s + " " + string.Join(" ", args); }
    }

    public static bool Has(string key) => Texts.ContainsKey(key);

    /// <summary>Repairs the converters make themselves (no fixup id of their own), for the same list.</summary>
    public static readonly string[] ConverterFixes = { "furniture.placing", "furniture.armor-stand" };

    /// <summary>Group of a repair in the "what the app can fix" list, in display order: texts "fixcat.*".</summary>
    public static readonly string[] FixCategories = { "item", "furniture", "armor", "model", "font", "sounds", "pack" };

    public static string FixCategory(string fixId) => fixId switch
    {
        "item.furniture-barriers" => "furniture",
        "item.armor-equippable" => "armor",
        _ when fixId.StartsWith("texture.") || fixId.StartsWith("atlas.") => "model",
        _ => fixId[..fixId.IndexOf('.')],
    };

    private static readonly Dictionary<string, (string Vi, string En)> Texts = new()
    {
        // ---- pack checker rules (see ValidationRules)
        ["json.invalid"] = ("JSON lỗi: {0}", "Invalid JSON: {0}"),
        ["json.not-object"] = ("Gốc JSON không phải object", "JSON root is not an object"),
        ["yaml.invalid"] = ("YAML lỗi: {0}", "Invalid YAML: {0}"),
        ["model.parent-invalid"] = ("parent \"{0}\" không phải key Minecraft hợp lệ", "parent \"{0}\" is not a valid Minecraft key"),
        ["client.model-missing"] = ("Model \"{0}\" không có trong pack lẫn client → item hiện ô tím đen", "model \"{0}\" is in neither the pack nor the client → purple/black item"),
        ["client.texture-missing"] = ("texture \"{0}\": \"{1}\" không có trong pack lẫn client", "texture \"{0}\": \"{1}\" is in neither the pack nor the client"),
        ["client.font-texture-missing"] = ("Ảnh \"{0}\" không có trong pack lẫn client → client bỏ cả font này", "image \"{0}\" is in neither the pack nor the client → the client rejects this whole font"),
        ["client.item-fields-lost"] = ("Ghi đè định nghĩa item vanilla nhưng thiếu trường mà client có: {0} (vd. khiên bị lật, mất trim)", "replaces the vanilla item definition without fields the client's has: {0} (e.g. shield flipped, trims lost)"),
        ["model.parent-missing"] = ("Không tìm thấy model parent \"{0}\" trong pack nào", "parent model \"{0}\" not found in any pack"),
        ["model.empty-elements"] = ("{0} element thiếu from/to/faces: Nexo không đọc được model này", "{0} element(s) without from/to/faces: Nexo fails to read this model"),
        ["model.texture-invalid"] = ("texture \"{0}\": \"{1}\" không phải key Minecraft hợp lệ", "texture \"{0}\": \"{1}\" is not a valid Minecraft key"),
        ["model.texture-missing"] = ("texture \"{0}\": \"{1}\" → thiếu {2}", "texture \"{0}\": \"{1}\" → {2} missing"),
        ["model.texture-missing.fix"] = ("texture \"{0}\": \"{1}\" → thiếu {2} (tự sửa: dùng \"{3}\")", "texture \"{0}\": \"{1}\" → {2} missing (auto-fix: use \"{3}\")"),
        ["model.texture-modelengine"] = ("texture \"{0}\": \"{1}\" do plugin ModelEngine tạo trên server; server không cài ModelEngine thì model này tím đen", "texture \"{0}\": \"{1}\" is made by the ModelEngine plugin on the server; without that plugin the model is purple/black"),
        ["pack.overlay-name"] = ("Thư mục overlay \"{0}\" không theo [a-z0-9-_]: Nexo bỏ qua pack.mcmeta này", "overlay directory \"{0}\" is not [a-z0-9-_]: Nexo rejects this pack.mcmeta"),
        ["item.duplicate-id"] = ("{0}: id item bị trùng (cũng có trong {1}); Nexo chỉ nạp một", "{0}: duplicate item id (also in {1}); Nexo loads only one of them"),
        ["item.model-invalid"] = ("{0}: {1} \"{2}\" không phải key hợp lệ", "{0}: {1} \"{2}\" is not a valid key"),
        ["item.model-missing"] = ("{0}: {1} \"{2}\" → không tìm thấy model", "{0}: {1} \"{2}\" → model not found"),
        ["item.texture-invalid"] = ("{0}: {1} \"{2}\" không phải key hợp lệ", "{0}: {1} \"{2}\" is not a valid key"),
        ["item.texture-missing"] = ("{0}: {1} \"{2}\" → không tìm thấy texture", "{0}: {1} \"{2}\" → texture not found"),
        ["model.unreferenced"] = ("Model \"{0}\" không được item hay model nào dùng", "model \"{0}\" is not referenced by any item or model"),

        ["fixcat.item"] = ("Item", "Items"),
        ["fixcat.furniture"] = ("Nội thất", "Furniture"),
        ["fixcat.armor"] = ("Giáp", "Armor"),
        ["fixcat.model"] = ("Model & texture", "Models & textures"),
        ["fixcat.font"] = ("Glyph & font", "Glyphs & fonts"),
        ["fixcat.sounds"] = ("Âm thanh", "Sounds"),
        ["fixcat.pack"] = ("Cấu trúc pack", "Pack structure"),

        // ---- fixups (Fixups.Catalog), for the "what the app can fix" list
        ["fix.item.duplicate-ids"] = ("Hai item trùng id, hoặc trùng id item mặc định của Nexo: đổi tên item sau để Nexo nạp đủ", "Two items with the same id, or an id of Nexo's default items: the later one is renamed so Nexo loads both"),
        ["fix.item.state-models"] = ("Cung, nỏ, cần câu tím đen khi kéo/lên dây/quăng: tạo model cho từng trạng thái", "Bows, crossbows, fishing rods purple/black while pulled, charged or cast: writes a model for each state"),
        ["fix.item.furniture-barriers"] = ("Nội thất đặt trên sàn không đập được, không xoay được hoặc barrier lệch khỏi model: thêm barrier khớp với model và cho xoay (Shift + chuột phải)", "Floor furniture that cannot be broken or rotated, or with barriers beside the model: adds barriers matching the model and lets it rotate (sneak + right click)"),
        ["fix.furniture.placing"] = ("Nội thất ItemsAdder không ghi chỗ đặt (placeable_on): chọn sàn hoặc tường theo model", "ItemsAdder furniture that does not say where it goes (placeable_on): floor or wall is chosen from the model"),
        ["fix.furniture.armor-stand"] = ("Nội thất làm cho giá đỡ giáp bị chìm dưới đất, chỉ thấy barrier: đặt lại đúng độ cao và cỡ", "Furniture made for armor stands sinks below the ground, only its barriers visible: put at the right height and size"),
        ["fix.item.armor-equippable"] = ("Giáp không hiện khi mặc: thêm equippable (vị trí mặc + bộ texture)", "Armor invisible when worn: adds the equippable component (slot + texture set)"),
        ["fix.item.cmd-component"] = ("Item vanilla (kiếm, giấy, khiên…) bị tím đen hoặc lật ngược: chuyển số custom_model_data sang Components, không cần thư mục minecraft/items", "Vanilla items (swords, paper, shields…) purple/black or upside down: moves custom_model_data to Components, no minecraft/items folder needed"),
        ["fix.item.vanilla-definitions"] = ("Gói bên thứ ba có override trên item vanilla: thêm định nghĩa item gốc vào chính gói đó để item vanilla không tím đen", "Third-party packs overriding vanilla items: adds the original item definition inside that pack so vanilla items are not purple/black"),
        ["fix.pack.json-trailing-text"] = ("File model/font còn chữ thừa sau phần JSON (dán nhầm) nên Nexo không đọc được: bỏ phần thừa", "Model/font files with leftover text after the JSON (a stray paste) that Nexo cannot read: the leftover is removed"),
        ["fix.pack.overlay-names"] = ("Tên thư mục overlay có ký tự lạ làm Nexo bỏ cả pack.mcmeta: đổi tên hợp lệ", "Overlay folder names with odd characters make Nexo reject pack.mcmeta: renamed"),
        ["fix.model.invalid-parent"] = ("Model có parent sai hoặc không tồn tại: bỏ parent để Nexo đọc được", "Models with an invalid or missing parent: parent removed so Nexo can read them"),
        ["fix.model.empty-elements"] = ("Model có khối rỗng (thiếu from/to/faces) làm Nexo không đọc được: xoá khối rỗng", "Models with empty elements (no from/to/faces) Nexo cannot read: the empty ones are removed"),
        ["fix.model.missing-textures"] = ("Model trỏ sai texture (thiếu namespace, gõ thiếu tên): trỏ lại đúng file có trong pack", "Models pointing at the wrong texture (missing namespace, cut-off name): pointed at the file in the pack"),
        ["fix.model.vanilla-overrides"] = ("Pack ItemsAdder ghi đè model item vanilla (potion, paper…): bỏ phần ghi đè để item vanilla bình thường", "ItemsAdder packs overriding vanilla item models (potion, paper…): overrides removed so vanilla items stay normal"),
        ["fix.model.override-refs"] = ("Override custom_model_data trỏ tới model không có: sửa namespace hoặc bỏ mục hỏng", "custom_model_data overrides pointing at missing models: namespace fixed or the broken entry removed"),
        ["fix.font.missing-textures"] = ("Glyph/font trỏ sai ảnh: trỏ lại đúng file có trong pack", "Glyphs/fonts pointing at the wrong image: pointed at the file in the pack"),
        ["fix.sounds.double-namespace"] = ("Tên âm thanh lặp namespace (a:a:b) làm Nexo bỏ cả sounds.json: sửa lại tên", "Sound names with the namespace twice (a:a:b) make Nexo drop sounds.json: names fixed"),
        ["fix.atlas.missing-sources"] = ("Atlas liệt kê texture không tồn tại: bỏ các dòng đó", "Atlases listing textures that do not exist: those lines are removed"),
        ["fix.model.unused-broken"] = ("Model hỏng mà không item nào dùng: bỏ ra để log Nexo sạch", "Broken models no item uses: left out so Nexo's log is clean"),
        ["fix.font.glyph-nexo-chars"] = ("Glyph trùng ký tự với glyph của Nexo (hỏng menu Nexo): đổi sang ký tự khác và báo lại", "Glyphs using a character of Nexo's own glyphs (breaks Nexo menus): given another character, and reported"),
        ["fix.font.vanilla-glyphs"] = ("Glyph dùng ảnh Minecraft đã bị xoá làm hỏng mọi emoji: tách ra font riêng, ảnh không còn thì bỏ glyph", "Glyphs using images Minecraft removed break every emoji: moved to their own font, left out when the image is gone"),
        ["fix.texture.power-of-two"] = ("Texture item cỡ lẻ (vd. 20x20) bị mờ: phóng lên cỡ 2ⁿ, giữ nét pixel", "Item textures of odd sizes (e.g. 20x20) look blurry: scaled to a power of two, pixels stay crisp"),

        // ---- server log patterns (ids from the Nexo profile's logPatterns)
        ["log.model-missing-texture"] = ("Model {0} dùng texture {1} nhưng texture không có trong pack", "Model {0} uses texture {1}, which is not in the pack"),
        ["log.atlas-missing-texture"] = ("Atlas {0} dùng texture {1} không có trong pack (thường do Nexo/vanilla)", "Atlas {0} uses texture {1}, which is not in the pack (usually Nexo/vanilla)"),
        ["log.item-no-equippable"] = ("Item {0} chưa có equippable; Nexo đã tự gán khi nạp", "Item {0} has no equippable component; Nexo assigned one while loading"),
        ["log.item-equippable-invalid"] = ("Item {0} chưa có equippable đúng: giáp sẽ không hiện", "Item {0} has no valid equippable component: the armor will not render"),
        ["log.failed-deserialize"] = ("Nexo không đọc được: {0}", "Nexo failed to read: {0}"),
        ["log.texture-bad-resolution"] = ("Texture {0} cỡ {1}x{2} không phải 2ⁿ: item bị mờ", "Texture {0} is {1}x{2}, not a power of two: blurry item"),
        ["log.generic"] = ("{0}", "{0}"),

        // ---- log origins / hints
        ["log.origin.app"] = ("Do app tạo", "Made by the app"),
        ["log.origin.stale"] = ("File cũ do app tạo trước đây", "Old file from an earlier run"),
        ["log.origin.other"] = ("Không do app tạo (bỏ qua)", "Not made by the app (ignored)"),
        ["log.hint.stale"] = ("File không còn trong đầu ra hiện tại: xoá {0} trên server (panel), vì SFTP không xoá được", "No longer in the current output: delete {0} on the server (panel); SFTP cannot delete it"),
        ["log.hint.fixup"] = ("Bật bản sửa {0} rồi chuyển đổi lại", "Enable fix {0} and convert again"),
        ["log.hint.pow2"] = ("Bật Tiện ích › Tuỳ chọn chuyển đổi › Đổi texture về cỡ 2ⁿ (CLI: bỏ --no-pow2-textures) rồi chuyển đổi lại", "Turn on Utilities › Conversion options › Power-of-two textures (CLI: drop --no-pow2-textures) and convert again"),
        ["log.hint.nexo-auto"] = ("Không cần làm gì: Nexo tự xử lý", "Nothing to do: Nexo handles it"),
    };
}
