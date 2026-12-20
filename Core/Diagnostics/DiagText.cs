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
        ["pack.overlay-name"] = ("Thư mục overlay \"{0}\" không theo [a-z0-9-_]: Nexo bỏ qua pack.mcmeta này", "overlay directory \"{0}\" is not [a-z0-9-_]: Nexo rejects this pack.mcmeta"),
        ["item.duplicate-id"] = ("{0}: id item bị trùng (cũng có trong {1}); Nexo chỉ nạp một", "{0}: duplicate item id (also in {1}); Nexo loads only one of them"),
        ["item.model-invalid"] = ("{0}: {1} \"{2}\" không phải key hợp lệ", "{0}: {1} \"{2}\" is not a valid key"),
        ["item.model-missing"] = ("{0}: {1} \"{2}\" → không tìm thấy model", "{0}: {1} \"{2}\" → model not found"),
        ["item.texture-invalid"] = ("{0}: {1} \"{2}\" không phải key hợp lệ", "{0}: {1} \"{2}\" is not a valid key"),
        ["item.texture-missing"] = ("{0}: {1} \"{2}\" → không tìm thấy texture", "{0}: {1} \"{2}\" → texture not found"),
        ["model.unreferenced"] = ("Model \"{0}\" không được item hay model nào dùng", "model \"{0}\" is not referenced by any item or model"),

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
