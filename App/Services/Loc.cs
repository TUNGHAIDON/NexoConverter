using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;

namespace NexoConverter.App.Services;

/// <summary>
/// Tiny live-switchable localization service. XAML binds through <see cref="TExtension"/> ({s:T Key}); switching
/// <see cref="Language"/> raises "Item[]" so every bound string updates without reloading views.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc I { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    public static event Action? LanguageChanged;

    private string _lang = "vi";
    public string Language
    {
        get => _lang;
        set
        {
            if (_lang == value) return;
            _lang = value == "en" ? "en" : "vi";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
            LanguageChanged?.Invoke();
        }
    }

    /// <summary>Number format of the shown language (1.907 / 46,35 MB in Vietnamese, 1,907 / 46.35 MB in English).</summary>
    public static System.Globalization.CultureInfo Culture => System.Globalization.CultureInfo.GetCultureInfo(I._lang == "en" ? "en-US" : "vi-VN");

    public string this[string key] => T(key);

    public static string T(string key)
    {
        if (Strings.TryGetValue(key, out var v)) return I._lang == "en" ? v.En : v.Vi;
        return key;
    }

    public static string F(string key, params object?[] args)
    {
        try { return string.Format(Culture, T(key), args); } catch { return T(key); }
    }

    private static readonly Dictionary<string, (string Vi, string En)> Strings = new()
    {
        // ---- shell
        ["Nav.Convert"] = ("Convert", "Convert"),
        ["Nav.Quick"] = ("Convert Pack", "Convert Pack"),
        ["Nav.Check"] = ("Kiểm tra pack", "Pack checks"),
        ["Nav.Push"] = ("NixSCP", "NixSCP"),
        ["Nav.Settings"] = ("Cài đặt", "Settings"),
        ["Nav.Utils"] = ("Tiện ích", "Utilities"),
        ["Nav.Help"] = ("Hướng dẫn", "Guide"),
        ["Nav.Version"] = ("Phiên bản {0}", "Version {0}"),
        ["Caption.Min"] = ("Thu nhỏ", "Minimize"),
        ["Caption.Max"] = ("Phóng to", "Maximize"),
        ["Caption.Close"] = ("Đóng", "Close"),
        ["Drop.Overlay"] = ("Thả thư mục hoặc file .zip để quét", "Drop a folder or .zip to scan"),

        // ---- quick convert
        ["Q.Selected"] = ("Đã chọn", "Selected"),
        ["Q.Entries"] = ("mục", "entries"),
        ["Q.Found"] = ("Tìm thấy {0:N0} item · {1:N0} file · {2}", "Found {0:N0} items · {1:N0} files · {2}"),
        ["Q.NoInput"] = ("Chưa chọn dữ liệu nguồn", "No input selected yet"),
        ["Q.Rescan"] = ("Quét lại", "Rescan"),
        ["Q.Convert"] = ("Chuyển đổi", "Convert"),
        ["Q.Cancel"] = ("Huỷ", "Cancel"),
        ["Q.Scanning"] = ("Đang quét…", "Scanning…"),
        ["Q.Opening"] = ("Đang mở dữ liệu nguồn…", "Opening input…"),
        ["Q.Converting"] = ("Đang chuyển đổi", "Converting"),
        ["Q.Source"] = ("Nguồn", "Source"),
        ["Q.Output"] = ("Đầu ra", "Output"),
        ["Q.PickSourceBtn"] = ("Chọn nguồn…", "Choose source…"),
        ["Q.PickSourceTip"] = ("Chọn file .zip, hoặc mở một thư mục rồi bấm \"Dùng thư mục này\"", "Pick a .zip, or open a folder and press \"Use this folder\""),
        ["Q.PickSource"] = ("Chọn nguồn: file .zip hoặc thư mục", "Choose the source: a .zip file or a folder"),
        ["Q.PickThisFolder"] = ("Dùng thư mục này", "Use this folder"),
        ["Q.ZipFilter"] = ("File nén", "Zip archive"),
        ["Q.GroupTip"] = ("Bấm để xem từng nguồn", "Click to list each source"),
        ["Q.HiddenGroups"] = ("ẩn {0} nhóm đang tắt trong Nội dung chuyển đổi", "{0} hidden (off in Content to convert)"),
        ["Cat.Assets"] = ("Model & texture", "Models & textures"),
        ["F.Furniture"] = ("Nội thất", "Furniture"),
        ["F.Furniture.Sub"] = ("Item có cơ chế furniture (Nexo/Oraxen) hoặc behaviours.furniture (ItemsAdder)", "Items with the furniture mechanic (Nexo/Oraxen) or behaviours.furniture (ItemsAdder)"),
        ["F.Blocks"] = ("Block", "Blocks"),
        ["F.Blocks.Sub"] = ("Item có custom_block, noteblock, stringblock, chorusblock (Nexo/Oraxen) hoặc block (ItemsAdder)", "Items with custom_block, noteblock, stringblock, chorusblock (Nexo/Oraxen) or block (ItemsAdder)"),
        ["F.PlainItems"] = ("Vật phẩm", "Plain items"),
        ["F.PlainItems.Sub"] = ("Item không thuộc loại nào bên dưới: vũ khí, công cụ, đồ ăn, cosmetic…", "Items of none of the kinds below: weapons, tools, food, cosmetics…"),

        // ---- utilities
        ["U.Title"] = ("Tiện ích", "Utilities"),
        ["U.Sub"] = ("Tuỳ chọn chuyển đổi, tiện ích cho Nexo và công cụ kiểm tra.", "Conversion options, extras for Nexo and checking tools."),
        ["U.TargetServer"] = ("Lên server (NixSCP)", "Server (NixSCP)"),
        ["U.TargetLocal"] = ("Thư mục", "Folder"),
        ["U.NeedNix"] = ("NixSCP chưa sẵn sàng: chọn nixscp.exe và site ở trang NixSCP", "NixSCP is not ready: pick nixscp.exe and a site on the NixSCP page"),
        ["U.PickNexo"] = ("Thư mục Nexo (mặc định: thư mục đầu ra ở Convert Pack\\Nexo). Chưa có settings.yml thì app tạo từ bản mặc định của Nexo.", "Nexo folder (default: Convert Pack's output folder\\Nexo). Without a settings.yml the app creates one from Nexo's default."),
        ["U.Docs"] = ("Tài liệu", "Docs"),
        ["U.Working"] = ("đang chạy…", "working…"),
        ["U.DoneServer"] = ("xong. Chạy /nexo reload all để áp dụng.", "done. Run /nexo reload all to apply it."),
        ["U.TE.DoneServer"] = ("xong. Restart server để áp dụng: chỉ reload thì shader GIF cũ của Nexo vẫn đè hiệu ứng.", "done. Restart the server to apply it: after a reload alone, Nexo's old GIF shaders still replace the effects."),
        ["U.TE.DoneLocal"] = ("xong. Đẩy settings.yml và file mới lên server rồi restart server.", "done. Upload settings.yml and the new files, then restart the server."),
        ["U.DoneLocal"] = ("xong. Đẩy settings.yml và file mới lên server rồi chạy /nexo reload all.", "done. Upload settings.yml and the new files, then run /nexo reload all."),
        ["U.Cancelled"] = ("Đã huỷ", "Cancelled"),
        ["U.Copied"] = ("Đã chép {0}", "Copied {0}"),
        ["U.Tools"] = ("Công cụ", "Tools"),
        ["U.ConvOptions"] = ("Tuỳ chọn chuyển đổi", "Conversion options"),
        ["U.ConvOptionsSub"] = ("Áp dụng cho mọi lần chuyển ở Convert Pack; tự lưu.", "Used by every conversion on Convert Pack; saved automatically."),
        ["U.Loose.Group"] = ("Pack thiếu cấu trúc", "Loose model folders"),
        ["U.Loose.Title"] = ("Tự dựng cấu trúc pack", "Build a pack structure"),
        ["U.Loose.Sub"] = ("Thư mục chỉ có file model .json + texture .png, không có assets/", "Folders with only model .json + texture .png, no assets/"),
        ["U.Loose.Off"] = ("Tắt", "Off"),
        ["U.Loose.Nexo"] = ("Dạng Nexo", "Nexo"),
        ["U.Loose.NexoTip"] = ("Dạng Nexo: items/<ns>.yml + pack/assets/<ns>/models/item, textures/item, textures/armor.", "Nexo: items/<ns>.yml + pack/assets/<ns>/models/item, textures/item, textures/armor."),
        ["U.Loose.Ia"] = ("Dạng ItemsAdder", "ItemsAdder"),
        ["U.Loose.IaTip"] = ("Dạng ItemsAdder: dựng một namespace ItemsAdder rồi chuyển như pack IA: items/itemsadder/<ns>/ + pack/external_packs/ItemsAdder/assets/<ns>.", "ItemsAdder: builds an ItemsAdder namespace and converts it like an IA pack: items/itemsadder/<ns>/ + pack/external_packs/ItemsAdder/assets/<ns>."),
        ["U.Loose.What"] = ("Dùng cho bộ item xuất từ Blockbench để rời (vd. sword.json + sword.png). App xếp model vào models/item, texture vào textures/item, sửa đường dẫn texture, bỏ parent không hợp lệ và tạo mỗi model một item: material đoán theo tên (kiếm, rìu, cung, khiên, cần câu…), model trạng thái (_0/_1/_2, _charged, _cast, _blocking) gắn vào item gốc, mũ 3D đeo trên đầu, *_icon.png thành item giáp và texture 2:1 *_chestplate / *_leggings thành lớp giáp. Đổi tuỳ chọn này thì app quét lại nguồn đang mở.", "For item sets exported from Blockbench as loose files (e.g. sword.json + sword.png). The app moves models to models/item and textures to textures/item, fixes texture paths, drops invalid parents and makes one item per model: material guessed from the name (sword, axe, bow, shield, fishing rod…), state models (_0/_1/_2, _charged, _cast, _blocking) attached to their item, 3D helmets worn on the head, *_icon.png as armor items and 2:1 *_chestplate / *_leggings textures as armor layers. Changing this option scans the opened source again."),
        ["U.PS.Title"] = ("PackSquash", "PackSquash"),
        ["U.PS.What"] = ("Tác dụng: nén resource pack do Nexo tạo (PNG, JSON, âm thanh) để pack nhỏ hơn, người chơi tải nhanh hơn. App tải PackSquash mới nhất từ GitHub (kiểm tra SHA-256), đặt vào pack/packsquash kèm packsquash.toml, rồi bật Pack.generation.packsquash. Chọn đúng hệ điều hành của server (thường là Linux x64). Nếu Nexo báo không chạy được packsquash trên Linux, cấp quyền chạy (chmod 755) cho file trên panel.", "What it does: compresses the pack Nexo generates (PNG, JSON, sounds) so players download less. The app downloads the latest PackSquash from GitHub (SHA-256 checked), puts it in pack/packsquash with a packsquash.toml and turns on Pack.generation.packsquash. Pick the server's OS (usually Linux x64). If Nexo cannot run packsquash on Linux, make the file executable (chmod 755) in your panel."),
        ["U.PS.Install"] = ("Cài & bật", "Install & enable"),
        ["U.PS.Disable"] = ("Tắt", "Turn off"),
        ["U.Lob.Title"] = ("LobFile (link tải pack)", "LobFile (pack download link)"),
        ["U.Lob.What"] = ("Tác dụng: Nexo tải resource pack lên LobFile và gửi link đó cho người chơi, không cần mở cổng hay tự host. Cần API key từ tài khoản LobFile (lobfile.com). App ghi Pack.server.type: LOBFILE và Pack.server.lobfile.api_key vào settings.yml; app không lưu key.", "What it does: Nexo uploads the resource pack to LobFile and sends players that link: no open port or self-hosting needed. Needs an API key from your LobFile account (lobfile.com). The app writes Pack.server.type: LOBFILE and Pack.server.lobfile.api_key into settings.yml and does not keep the key."),
        ["U.Lob.Key"] = ("API key của LobFile", "LobFile API key"),
        ["U.Lob.Apply"] = ("Áp dụng", "Apply"),
        ["U.Mob.Note"] = ("Tự xếp pack mob đã mua vào đúng thư mục của MythicMobs, ModelEngine và Nexo.", "Sorts bought mob packs into the right MythicMobs, ModelEngine and Nexo folders."),
        ["M.Entries"] = ("mob", "mobs"),
        ["M.NoneYet"] = ("Chưa có pack mob nào", "No mob packs yet"),
        ["M.Found"] = ("Tìm thấy {0:N0} pack · {1:N0} model · {2:N0} mob", "Found {0:N0} packs · {1:N0} models · {2:N0} mobs"),
        ["M.Copies"] = ("bỏ qua {0} bản trùng", "{0} copies left out"),
        ["M.Summary"] = ("{0}/{1} pack được chọn", "{0}/{1} packs selected"),
        ["M.PackSub"] = ("{0:N0} mob · {1:N0} model", "{0:N0} mobs · {1:N0} models"),
        ["M.NoPacks"] = ("Không thấy pack mob (MythicMobs hoặc ModelEngine) trong {0}", "No mob packs (MythicMobs or ModelEngine) in {0}"),
        ["M.Installing"] = ("Đang cài", "Installing"),
        ["M.Target"] = ("Cài vào", "Install to"),
        ["M.TargetHint"] = ("MythicMobs và ModelEngine được đặt cạnh thư mục Nexo này", "MythicMobs and ModelEngine go next to this Nexo folder"),
        ["M.DropTitle"] = ("Kéo thả pack mob vào đây", "Drag a mob pack here"),
        ["M.DropSub"] = ("Nhận file .zip, .rar, .7z hoặc thư mục, một pack hay nhiều pack cùng lúc. App tự tìm mob, model .bbmodel và âm thanh bên trong.", "Takes a .zip, .rar, .7z or a folder, one pack or many at once. The app finds the mobs, .bbmodel models and sounds inside."),
        ["M.CopySpawn"] = ("Chép lệnh gọi mob", "Copy the spawn command"),
        ["M.Done"] = ("Cài pack mob hoàn tất", "Mob packs installed"),
        ["M.Cancelled"] = ("Đã huỷ cài pack mob", "Install cancelled"),
        ["M.CancelledLine"] = ("File đã chép trước khi huỷ vẫn còn. Cài lại để chép nốt.", "Files copied before the cancel stay. Install again to copy the rest."),
        ["M.Failed"] = ("Cài pack mob thất bại", "Install failed"),
        ["M.DoneLine"] = ("{0:N0} pack · {1:N0} model · {2:N0} mob · {3:N0} file đã chép · {4:N0} đã có sẵn · {5:N0} giữ bản cũ · {6:N0} cảnh báo · {7}", "{0:N0} packs · {1:N0} models · {2:N0} mobs · {3:N0} files copied · {4:N0} already there · {5:N0} old ones kept · {6:N0} warnings · {7}"),
        ["M.NextServer"] = ("Tiếp theo: chạy /meg reload, /mm reload rồi /nexo reload all.", "Next: run /meg reload, /mm reload, then /nexo reload all."),
        ["M.NextLocal"] = ("Tiếp theo: chép MythicMobs, ModelEngine và Nexo vào plugins của server, rồi chạy /meg reload, /mm reload, /nexo reload all.", "Next: copy MythicMobs, ModelEngine and Nexo into the server's plugins folder, then run /meg reload, /mm reload, /nexo reload all."),
        ["MI.Entries"] = ("item", "items"),
        ["MI.NoneYet"] = ("Chưa có item nào", "No items yet"),
        ["MI.Found"] = ("Tìm thấy {0:N0} item · bỏ qua {1:N0} (nội thất, block, đĩa nhạc, tranh)", "Found {0:N0} items · {1:N0} left out (furniture, blocks, discs, paintings)"),
        ["MI.NoItems"] = ("Không thấy item nào chuyển được trong {0}", "No items to convert in {0}"),
        ["MI.WithStats"] = ("{0:N0} item có chỉ số riêng (sát thương, giáp…). Chỉ số không được chuyển, hãy đặt lại trong MMOItems.", "{0:N0} items have attributes of their own (damage, armor…). These are not converted, set them in MMOItems."),
        ["MI.Working"] = ("Đang thêm", "Adding"),
        ["MI.Target"] = ("Thêm vào", "Add to"),
        ["MI.TargetHint"] = ("Item được thêm vào thư mục MMOItems nằm cạnh thư mục Nexo này", "Items are added to the MMOItems folder next to this Nexo folder"),
        ["MI.DropTitle"] = ("Kéo thả pack hoặc thư mục Nexo vào đây", "Drag a pack or a Nexo folder here"),
        ["MI.DropSub"] = ("Nhận thư mục hoặc .zip của ItemsAdder, Oraxen, Nexo. App tự chia item theo loại của MMOItems.", "Takes a folder or .zip of ItemsAdder, Oraxen or Nexo. The app sorts the items into MMOItems types."),
        ["MI.Types"] = ("Loại item cần chuyển", "Item types to convert"),
        ["MI.TypesOn"] = ("Bật {0}/{1} loại", "{0}/{1} types on"),
        ["MI.TypeSub"] = ("{0:N0}/{1:N0} item", "{0:N0}/{1:N0} items"),
        ["MI.ChangeType"] = ("Đổi loại MMOItems", "Change the MMOItems type"),
        ["MI.G.Melee"] = ("Vũ khí cận chiến", "Melee weapons"),
        ["MI.G.Ranged"] = ("Vũ khí tầm xa và phép", "Ranged and magic weapons"),
        ["MI.G.Worn"] = ("Giáp và phụ kiện", "Armor and accessories"),
        ["MI.G.Other"] = ("Công cụ và loại khác", "Tools and the rest"),
        ["MI.Done"] = ("Đã thêm item vào MMOItems", "Items added to MMOItems"),
        ["MI.Cancelled"] = ("Đã huỷ thêm item", "Cancelled"),
        ["MI.CancelledLine"] = ("Loại đã ghi trước khi huỷ vẫn còn. Chuyển lại để thêm nốt.", "Types written before the cancel stay. Convert again to add the rest."),
        ["MI.Failed"] = ("Thêm item thất bại", "Adding the items failed"),
        ["MI.DoneLine"] = ("{0:N0} item mới · {1:N0} đã có sẵn, giữ nguyên · {2}", "{0:N0} new items · {1:N0} already there, kept · {2}"),
        ["MI.NextServer"] = ("Tiếp theo: chạy /mmoitems reload. Server cần có pack Nexo của các item này.", "Next: run /mmoitems reload. The server needs the Nexo pack of these items."),
        ["MI.NextLocal"] = ("Tiếp theo: đưa MMOItems/item lên server rồi chạy /mmoitems reload. Nếu server đã có item riêng thì đừng chép đè, hãy chọn NixSCP ở mục Thêm vào.", "Next: put MMOItems/item on the server and run /mmoitems reload. If the server has items of its own, do not overwrite them: choose NixSCP under Add to."),
        ["U.Mob.Pick"] = ("Chọn pack mob: file nén hoặc thư mục", "Choose the mob pack: an archive or a folder"),
        ["U.Mob.Install"] = ("Cài pack mob", "Install mob pack"),
        ["U.Mob.What"] = (
            "Server cần có plugin MythicMobs và ModelEngine.\n\nApp xếp file\n• Mob, skill, item, drop: MythicMobs/Packs/<tên pack>, mỗi pack một thư mục riêng.\n• Model .bbmodel: ModelEngine/blueprints. ModelEngine tự tạo model và texture, Nexo tự gộp vào pack.\n• Âm thanh, model item riêng của pack: Nexo/pack/external_packs/<tên pack>, có sửa lỗi như khi chuyển đổi.\nMythicMobs và ModelEngine nằm cạnh thư mục Nexo đã chọn.\n\nApp tự làm\n• Mở file nén nằm trong pack, bỏ bản trùng và phần ModelEngine đã tạo sẵn.\n• Không ghi đè file .yml, .bbmodel đã có trên server mà nội dung khác.\n• Báo model thiếu, mob trùng tên, và liệt kê lệnh gọi từng mob.\n\nSau khi cài\n1. /meg reload\n2. /mm reload\n3. /nexo reload all\n4. /mm mobs spawn <tên mob>\n\nPhần ItemsAdder/Oraxen của pack: dùng trang Convert Pack.",
            "The server needs the MythicMobs and ModelEngine plugins.\n\nWhere files go\n• Mobs, skills, items, drops: MythicMobs/Packs/<pack>, one folder per pack.\n• .bbmodel models: ModelEngine/blueprints. ModelEngine makes the models and textures, Nexo merges them into its pack.\n• The pack's own sounds and item models: Nexo/pack/external_packs/<pack>, with the same fixes as a conversion.\nMythicMobs and ModelEngine sit next to the chosen Nexo folder.\n\nThe app also\n• Opens archives inside the pack, leaves out copies and what ModelEngine had already generated.\n• Never replaces a .yml or .bbmodel on the server that has other content.\n• Reports missing models and mobs with the same name, and lists the spawn command of every mob.\n\nAfter installing\n1. /meg reload\n2. /mm reload\n3. /nexo reload all\n4. /mm mobs spawn <mob>\n\nItemsAdder/Oraxen parts of a pack: use the Convert Pack page."),
        ["U.TE.Title"] = ("Text Effects by Akis", "Text Effects by Akis"),
        ["U.TE.What"] = ("Tác dụng: chữ có hiệu ứng động (cầu vồng, gợn sóng, viền, 3D, phát sáng, rung…) bằng core shader. Màu của chữ chính là mã kích hoạt: dùng đúng mã màu, ví dụ <#E6FFFE>Chữ cầu vồng trong tên item, lore, chat, hologram. App tải bản mới nhất từ Modrinth (kiểm tra SHA-512) vào pack/external_packs, sau đó restart server. App đặt Glyphs.generate_gif_shaders: false trong settings.yml, vì shader GIF của Nexo đè mất hiệu ứng: glyph GIF chạy bằng shader sẽ đứng yên. Pack thay shader chữ khác (như MythicHud) phải gộp tay.", "What it does: animated text (rainbow, wave, outline, 3D, glow, shake…) through core shaders. The text colour is the trigger: use the exact colour, e.g. <#E6FFFE>Rainbow text in item names, lore, chat or holograms. The app downloads the latest version from Modrinth (SHA-512 checked) into pack/external_packs; then restart the server. The app sets Glyphs.generate_gif_shaders: false in settings.yml, because Nexo's GIF shaders replace the effects: GIF glyphs animated by a shader stop moving. Other packs that replace the text shaders (such as MythicHud) must be merged by hand."),
        ["U.TE.Install"] = ("Tải & cài", "Download & install"),
        ["U.TE.CodesTitle"] = ("Mã màu hiệu ứng", "Effect colours"),
        ["U.TE.Codes"] = ("Bấm một ô để chép thẻ MiniMessage, rê chuột để xem các hàm hiệu ứng. Ảnh động chỉ mô phỏng gần đúng shader.", "Click a tile to copy its MiniMessage tag, hover to see its effect functions. The animation only approximates the shader."),
        ["U.TE.Reset"] = ("Về mặc định của pack", "Pack defaults"),
        ["U.TE.EditHelp"] = ("Mỗi dòng là một màu chữ và các hiệu ứng của nó, ghi vào text_effects_config.glsl của pack khi bấm Tải & cài: TEXT_EFFECT(0xFF00AA) { rainbow(); wave(); outline(0x000000); }. Hiệu ứng: màu recolor, rainbow, gradient, bands, flow, shine, sparkle, chromatic, pulse, blink; chuyển động wave, jump, sway, bounce, shake, glitch; hình dạng outline, extrude, glow, shadowColor, noShadow (tham số xem GitHub). Tránh hai mã chỉ lệch 1–3 mỗi kênh màu vì pack sẽ lẫn bóng chữ của chúng.", "One line per text colour and its effects, written into the pack's text_effects_config.glsl by Download & install: TEXT_EFFECT(0xFF00AA) { rainbow(); wave(); outline(0x000000); }. Effects: colour recolor, rainbow, gradient, bands, flow, shine, sparkle, chromatic, pulse, blink; movement wave, jump, sway, bounce, shake, glitch; shape outline, extrude, glow, shadowColor, noShadow (arguments on GitHub). Avoid two colours only 1–3 apart per channel: the pack mixes up their shadows."),
        ["U.TE.Use"] = ("Cách dùng", "How to use"),
        ["U.TE.Use.Intro"] = ("Đặt mã màu ngay trước chữ. Tuỳ plugin, mã viết dạng <#E6FFFE> hoặc &#E6FFFE. Đừng chèn mã màu khác (&f, &a…) hay chuyển màu vào giữa. Bấm một ví dụ để chép.", "Put the colour right before the text. Depending on the plugin it is written <#E6FFFE> or &#E6FFFE. Do not put another colour (&f, &a…) or a gradient in between. Click an example to copy it."),
        ["U.TE.Use.Command"] = ("Lệnh trong chat", "Chat command"),
        ["U.TE.Use.Command.Note"] = ("Cách thử nhanh nhất, cần OP. @a gửi cho mọi người, @s chỉ mình bạn.", "The quickest test, needs OP. @a sends it to everyone, @s only to you."),
        ["U.TE.Use.Title"] = ("Chữ giữa màn hình", "Title on screen"),
        ["U.TE.Use.Title.Note"] = ("Cần OP. Dòng nhỏ bên dưới: đổi title thứ hai thành subtitle.", "Needs OP. For the small line below, change the second title to subtitle."),
        ["U.TE.Use.Chat"] = ("Người chơi tự gõ trong chat", "Players typing in chat"),
        ["U.TE.Use.Chat.Note"] = ("Mặc định Nexo không đọc mã người chơi gõ. Muốn bật: Plugin.formatting.chat_standard_tags: true trong settings.yml của Nexo, rồi /nexo reload all. Lưu ý: khi đó ai cũng dùng được mọi thẻ, kể cả chữ bấm để mở link hoặc chạy lệnh. Có plugin chat riêng thì theo plugin đó (EssentialsXChat: &#E6FFFE, quyền essentials.chat.rgb).", "By default Nexo ignores tags typed by players. To allow them: Plugin.formatting.chat_standard_tags: true in Nexo's settings.yml, then /nexo reload all. Note: everyone can then use every tag, including text that opens a link or runs a command when clicked. With a chat plugin, follow that plugin (EssentialsXChat: &#E6FFFE, permission essentials.chat.rgb)."),
        ["U.TE.Use.Nexo"] = ("Item Nexo", "Nexo items"),
        ["U.TE.Use.Nexo.Note"] = ("Dùng cho itemname và lore trong Nexo/items, rồi /nexo reload all.", "For itemname and lore in Nexo/items, then /nexo reload all."),
        ["U.TE.Use.DeluxeMenus"] = ("DeluxeMenus", "DeluxeMenus"),
        ["U.TE.Use.DeluxeMenus.Note"] = ("Dùng cho menu_title, display_name và lore trong DeluxeMenus/gui_menus, rồi /dm reload.", "For menu_title, display_name and lore in DeluxeMenus/gui_menus, then /dm reload."),
        ["U.TE.Use.Tab"] = ("Plugin TAB", "TAB plugin"),
        ["U.TE.Use.Tab.Note"] = ("Tên: customtabname, tabprefix trong TAB/groups.yml. Đầu, cuối tab và scoreboard: TAB/config.yml. Xong chạy /tab reload. Tên trên đầu nhân vật chỉ nhận 16 màu thường; dùng được cho tagprefix, tagsuffix.", "Names: customtabname, tabprefix in TAB/groups.yml. Header, footer and scoreboard: TAB/config.yml. Then /tab reload. The name above a player's head only takes the 16 basic colours; tagprefix and tagsuffix work."),
        ["U.TE.Use.LuckPerms"] = ("Tiền tố LuckPerms", "LuckPerms prefix"),
        ["U.TE.Use.LuckPerms.Note"] = ("Đổi vip thành tên nhóm của bạn. Tiền tố chỉ hiện ở nơi có plugin đọc nó, như TAB hoặc plugin chat hỗ trợ &#.", "Change vip to your group. The prefix only shows where a plugin reads it, such as TAB or a chat plugin that supports &#."),
        ["U.TE.Use.Hologram"] = ("Hologram", "Holograms"),
        ["U.TE.Use.Hologram.Note"] = ("DecentHolograms: như ví dụ. FancyHolograms: <#E6EFFA>WELCOME.", "DecentHolograms: as shown. FancyHolograms: <#E6EFFA>WELCOME."),
        ["U.TE.Edit"] = ("Đổi hiệu ứng", "Change effects"),
        ["Q.Browse"] = ("Duyệt…", "Browse…"),
        ["Q.OutputHint"] = ("Thư mục Nexo sẽ được tạo bên trong", "A Nexo folder is created inside it"),
        ["Q.DropTitle"] = ("Kéo thả thư mục plugin hoặc file .zip vào đây", "Drag a plugin folder or .zip here"),
        ["Q.DropSub"] = ("Hỗ trợ ItemsAdder (contents/ hoặc thư mục namespace có configs/, resourcepack/), Oraxen (items/, pack/), Nexo và resource pack chỉ có models/textures. Có thể chọn cả thư mục chứa nhiều pack và file .zip.", "Supports ItemsAdder (contents/ or a namespace folder with configs/, resourcepack/), Oraxen (items/, pack/), Nexo and plain resource packs (models/textures only). A folder holding many packs and .zip files works too."),
        ["Q.SelectAll"] = ("Chọn tất cả", "Select all"),
        ["Q.Defaults"] = ("Mặc định", "Defaults"),
        ["Q.NoPlugins"] = ("Không tìm thấy thư mục ItemsAdder/Oraxen trong nguồn đã chọn", "No ItemsAdder/Oraxen data folder found in the selected input"),
        ["Q.UseMobCard"] = ("Pack mob: sang tab Convert Mob Pack để cài.", "Mob pack: install it on the Convert Mob Pack tab."),
        ["Q.NoPluginsFound"] = ("Không có dữ liệu ItemsAdder/Oraxen/Nexo để chuyển. Chỉ thấy: {0} (chưa hỗ trợ)", "No ItemsAdder/Oraxen/Nexo data to convert. Found only: {0} (not supported)"),
        ["Q.SkippedRoot"] = ("{0} · bỏ qua (trùng với bản {1})", "{0} · skipped (same as the {1} copy)"),
        ["Q.Options"] =("Tuỳ chọn chuyển đổi", "Conversion options"),
        ["Q.OptionsSub"] = ("Nội dung cần chuyển đổi", "Content to convert"),
        ["Q.MovedToUtils"] = ("Sửa lỗi & làm sạch, Đầu ra (zip, file trùng, resource pack thuần) và Pack thiếu cấu trúc nằm ở trang Tiện ích.", "Fixes & cleanup, Output (zip, conflicts, plain resource packs) and Loose model folders are on the Utilities page."),
        ["Q.OpenUtilOptions"] = ("Mở Tiện ích", "Open Utilities"),
        ["Q.LooseFound"] = ("Tìm thấy {0} thư mục model rời (.json + .png, chưa có cấu trúc pack). App có thể tự dựng pack rồi chuyển; chọn dạng ItemsAdder trong Tiện ích › Pack thiếu cấu trúc.", "Found {0} folder(s) of loose models (.json + .png, no pack structure). The app can build a pack and convert it; pick the ItemsAdder form in Utilities › Loose model folders."),
        ["Q.LooseBuild"] = ("Dựng pack Nexo", "Build a Nexo pack"),
        ["Q.LooseBuilt"] = ("Đã tự dựng cấu trúc pack cho {0} thư mục model rời ({2}): {1} item. Đổi kiểu trong Tiện ích › Pack thiếu cấu trúc.", "Built a pack structure for {0} loose model folder(s) ({2}): {1} item(s). Change it in Utilities › Loose model folders."),
        ["Q.FixBugs"] = ("Sửa lỗi converter của Nexo", "Fix Nexo converter bugs"),
        ["Q.FixBugsSub"] = ("Áp dụng hành vi đúng ở những chỗ converter Nexo 1.19.1 bị lỗi", "Apply the intended behaviour where Nexo 1.19.1's converter is buggy"),
        ["Q.Sanitize"] = ("Làm sạch model JSON", "Sanitize model JSON"),
        ["Q.SanitizeSub"] = ("Sửa parent/texture không hợp lệ khiến Nexo bỏ qua model", "Repair invalid parent/texture keys that make Nexo drop models"),
        ["Q.Pow2"] = ("Đổi texture về cỡ 2ⁿ", "Power-of-two textures"),
        ["Q.Pow2Sub"] = ("Ảnh item cỡ lẻ được phóng lên cỡ 2, 4, 8, 16… để không bị mờ", "Odd-sized item images are scaled to 2, 4, 8, 16… so they are not blurry"),
        ["Q.Zip"] = ("Tạo Nexo.zip", "Create Nexo.zip"),
        ["Q.ZipSub"] = ("Nén thư mục Nexo đầu ra thành một file zip", "Also pack the output Nexo folder into a zip"),
        ["Q.Conflict"] = ("Khi file đã tồn tại", "When a file already exists"),
        ["Q.Skip"] = ("Bỏ qua file đã có", "Skip existing"),
        ["Q.Overwrite"] = ("Ghi đè", "Overwrite"),
        ["Q.Rename"] = ("Tự đổi tên", "Auto-rename"),
        ["Q.RenameTip"] = ("File cấu hình trùng tên được lưu thành ten_1.yml, ten_2.yml…; file giống hệt bị bỏ qua; texture/model giữ bản cũ (đổi tên sẽ làm hỏng đường dẫn).", "Conflicting config files are saved as name_1.yml, name_2.yml…; identical files are skipped; textures/models keep the existing file (renaming would break paths)."),
        ["Q.PlainPack"] = ("Chuyển đổi Resource pack", "Convert resource packs"),
        ["Q.PlainPackSub"] = ("Pack chỉ có assets/, không kèm ItemsAdder/Oraxen (vd. pack của MMOItems, ModelEngine)", "Packs with only assets/, no ItemsAdder/Oraxen configs (e.g. MMOItems or ModelEngine packs)"),
        ["Q.PlainPackIa"] = ("Dạng ItemsAdder", "ItemsAdder"),
        ["Q.PlainPackIaTip"] = ("Dạng ItemsAdder: mỗi model tuỳ chỉnh thành một item, giữ material, số CMD nằm ở Components của item (Nexo không sửa item vanilla). Item vào items/itemsadder/<pack>/<pack>.yml, model/texture vào pack/external_packs/ItemsAdder/assets, giống một pack ItemsAdder đã chuyển.", "ItemsAdder: every custom model becomes an item, keeping its material; the CMD number stays in the item's Components (Nexo leaves vanilla items alone). Items go to items/itemsadder/<pack>/<pack>.yml, models/textures to pack/external_packs/ItemsAdder/assets, like a converted ItemsAdder pack."),
        ["Q.PlainPackExt"] = ("Gói bên thứ ba", "Third-party pack"),
        ["Q.PlainPackExtTip"] = ("Gói bên thứ ba: chép nguyên pack vào pack/external_packs/<pack>, không tạo item Nexo. Chọn khi plugin khác (MMOItems, ModelEngine…) tự quản lý item và chỉ cần Nexo gửi kèm pack.", "Third-party pack: the pack is copied unchanged to pack/external_packs/<pack>, no Nexo items. Pick this when another plugin (MMOItems, ModelEngine…) owns the items and Nexo only has to ship the pack."),
        ["U.Loose.OffTip"] = ("Tắt: thư mục model rời chỉ được báo khi quét, không được chuyển.", "Off: loose model folders are only reported by the scan, not converted."),
        ["Q.PlainPackGroup"] = ("Resource pack thuần", "Plain resource packs"),
        ["Q.PlainPackNexo"] = ("Dạng Nexo", "Nexo"),
        ["Q.PlainPackNexoTip"] = ("Dạng Nexo: mỗi model tuỳ chỉnh thành một item, giữ material, số CMD nằm ở Components của item. Item vào items/<pack>.yml, model/texture vào pack/assets: cấu trúc gốc của Nexo, dễ sửa tay nhất.", "Nexo: every custom model becomes an item, keeping its material; the CMD number stays in the item's Components. Items go to items/<pack>.yml, models/textures to pack/assets: Nexo's own layout, the easiest to edit by hand."),
        ["Q.Log"] = ("Nhật ký", "Log"),
        ["Q.ClearLog"] = ("Xoá", "Clear"),
        ["Q.CopyLog"] = ("Sao chép", "Copy"),
        ["Q.ResultTitle"] = ("Chuyển đổi hoàn tất", "Conversion finished"),
        ["Q.ResultErrors"] = ("Đã chuyển đổi, có {0} lỗi cần xem", "Converted, {0} error(s) to look at"),
        ["Q.ResultCancelled"] = ("Đã huỷ chuyển đổi", "Conversion cancelled"),
        ["Q.ResultFailed"] = ("Chuyển đổi thất bại", "Conversion failed"),
        ["Q.ResultLine"] = ("{0:N0} file đã ghi · {1:N0} bỏ qua · {2:N0} cảnh báo · {3:N0} lỗi · {4}", "{0:N0} written · {1:N0} skipped · {2:N0} warnings · {3:N0} errors · {4}"),
        ["Q.GlyphChanged"] = ("{0} glyph trùng ký tự với glyph của Nexo nên đã được đổi sang ký tự ngẫu nhiên (bôi đen để chép, tìm trong file glyph). Chỗ nào gõ ký tự cũ cần sửa lại hoặc dùng <glyph:id>:", "{0} glyph(s) used a char of a Nexo glyph and got a random char instead (select to copy, search the glyph files). Texts typing the old char need updating, or use <glyph:id>:"),
        ["Q.OpenFolder"] = ("Mở thư mục", "Open folder"),
        ["Q.NeedOutput"] = ("Hãy chọn thư mục đầu ra", "Please choose an output folder"),
        ["Q.Broken"] = ("{0} file lỗi", "{0} broken"),
        ["Q.BrokenTip"] = ("Không đọc được YAML: {0}", "Could not parse YAML: {0}"),
        ["Q.PartOfItems"] = ("thuộc Item", "part of Items"),
        ["Q.CountItems"] = ("{0:N0} item", "{0:N0} items"),
        ["Q.CountEntries"] = ("{0:N0} mục", "{0:N0} entries"),
        ["Q.CountFiles"] = ("{0:N0} file", "{0:N0} files"),
        ["Q.ScanFailed"] = ("Quét thất bại: {0}", "Scan failed: {0}"),
        ["Q.SkippedCount"] = ("{0} bản trùng bị bỏ qua", "{0} duplicates skipped"),
        ["Q.ContentsOnly.Cache"] = ("Bạn đang quét riêng thư mục contents. Ký tự của glyph (font_images) được ItemsAdder lưu trong {0}\\storage — hãy quét cả thư mục {0} để glyph giữ đúng ký tự như trên server cũ, nếu không Nexo sẽ cấp ký tự mới.",
                                    "You scanned the contents folder only. ItemsAdder keeps the glyph (font_images) characters in {0}\\storage — scan the whole {0} folder so glyphs keep the characters they had on the old server, otherwise Nexo assigns new ones."),
        ["Q.ContentsOnly"] = ("Bạn đang quét riêng thư mục contents. Nên quét cả thư mục {0} để app đọc được ký tự glyph (font_images) mà ItemsAdder đã lưu trong storage.",
                              "You scanned the contents folder only. Scan the whole {0} folder so the app can read the glyph (font_images) characters ItemsAdder stored in storage."),
        ["Q.ContentsOnly.NoPlugin"] = ("Bạn đang quét riêng thư mục contents. Ký tự của glyph (font_images) nằm trong thư mục storage của ItemsAdder; không có nó, Nexo sẽ cấp ký tự mới. Nếu còn thư mục ItemsAdder đầy đủ (có storage), hãy chọn thư mục đó.",
                                       "You scanned a contents folder only. The glyph (font_images) characters are in ItemsAdder's storage folder; without it Nexo assigns new ones. If you have the whole ItemsAdder folder (with storage), pick that instead."),
        ["Q.ScanPluginFolder"] = ("Quét thư mục {0}", "Scan the {0} folder"),
        ["Q.ExcludePack"] = ("Loại pack này: ẩn khỏi kết quả quét và không chuyển đổi", "Leave this pack out: hide it from the scan and do not convert it"),
        ["Q.RestorePack"] = ("Đưa pack này trở lại", "Bring this pack back"),
        ["Q.ExcludedCount"] = ("đã loại {0} pack", "{0} packs left out"),
        ["Q.RestoreAll"] = ("Khôi phục pack đã loại", "Restore left-out packs"),
        ["Q.RestoreAllTip"] = ("Đưa mọi pack đã loại trở lại kết quả quét", "Bring every left-out pack back into the scan"),
        ["Q.CancelScan"] = ("Huỷ quét", "Cancel scan"),
        ["Q.Cancelling"] = ("Đang huỷ quét…", "Cancelling scan…"),
        ["Q.ScanCancelled"] = ("Đã huỷ quét", "Scan cancelled"),
        ["Q.NotScanned"] = ("Chưa quét — bấm Quét lại", "Not scanned — click Rescan"),
        ["Q.NothingFound"] = ("Đã quét, chưa có gì để chuyển", "Scanned, nothing to convert yet"),
        ["Q.ScanResult"] = ("Kết quả quét", "Scan result"),
        ["Q.ScanSummary"] = ("{0} nhóm · {1} mục", "{0} groups · {1} entries"),
        ["Q.ExpandAll"] = ("Mở tất cả", "Expand all"),
        ["Q.CollapseAll"] = ("Thu gọn tất cả", "Collapse all"),
        ["Q.ToggleScan"] = ("Thu gọn / mở rộng kết quả quét", "Collapse / expand the scan result"),
        ["Q.OptGroupContent"] = ("Nội dung chuyển đổi", "Content to convert"),
        ["Q.OptGroupFix"] = ("Sửa lỗi & làm sạch", "Fixes & cleanup"),
        ["Q.OptGroupOutput"] = ("Đầu ra", "Output"),

        // ---- content features (grouped like docs.nexomc.com/configuration)
        ["FG.Core"] = ("Cốt lõi", "Core"),
        ["FG.Items"] = ("Item", "Items"),
        ["FG.Glyphs"] = ("Glyph", "Glyphs"),
        ["FG.Sounds"] = ("Âm thanh", "Sounds"),
        ["FG.Dialogs"] = ("Hộp thoại", "Dialogs"),
        ["F.Settings"] = ("Cài đặt plugin", "Plugin settings"),
        ["F.Settings.Sub"] = ("settings.yml, mechanics.yml, messages/ đã chuyển từ Oraxen", "settings.yml, mechanics.yml, messages/ converted from Oraxen"),
        ["F.ResourcePack"] = ("Resource pack", "ResourcePack"),
        ["F.ResourcePack.Sub"] = ("Resource pack thuần (không kèm plugin): CMD, item model… Model/texture của item ItemsAdder/Oraxen luôn đi kèm item", "Plain resource packs (no plugin): CMD, item models… Models/textures of ItemsAdder/Oraxen items always come with the items"),
        ["F.Items"] = ("Item", "Items"),
        ["F.Items.Sub"] = ("Công tắc tổng cho mọi loại item bên dưới", "Master switch of every kind of item below"),
        ["F.Recipes"] = ("Công thức chế tạo", "Recipes"),
        ["F.Recipes.Sub"] = ("recipes/ (shaped, shapeless, furnace…)", "recipes/ (shaped, shapeless, furnace…)"),
        ["F.PlayerArmor"] = ("Giáp người chơi", "Custom player armors"),
        ["F.PlayerArmor.Sub"] = ("Material _HELMET, _CHESTPLATE, _LEGGINGS, _BOOTS, hoặc item có cấu trúc giáp (CustomArmor, equippable, mũ đội)", "Material _HELMET, _CHESTPLATE, _LEGGINGS, _BOOTS, or items with an armor structure (CustomArmor, equippable, hats)"),
        ["F.MobArmor"] = ("Giáp cho thú", "Custom mob armor"),
        ["F.MobArmor.Sub"] = ("Giáp ngựa, sói, lạc đà không bướu, nautilus, yên & dây cương (CustomArmor)", "Horse, wolf, llama, nautilus armor, saddles & harnesses (CustomArmor)"),
        ["F.Elytras"] = ("Elytra tuỳ chỉnh", "Custom elytras"),
        ["F.Elytras.Sub"] = ("Item ELYTRA, có component glider hoặc CustomArmor.elytra", "ELYTRA items, glider component or CustomArmor.elytra"),
        ["F.Glyphs"] = ("Glyph", "Glyphs"),
        ["F.Glyphs.Sub"] = ("glyphs/ (font_images của ItemsAdder)", "glyphs/ (ItemsAdder font_images)"),
        ["F.Sounds"] = ("Âm thanh", "Sounds"),
        ["F.Sounds.Sub"] = ("sounds.yml, file .ogg và sounds.json trong pack", "sounds.yml, .ogg files and sounds.json in the pack"),
        ["F.Paintings"] = ("Tranh tuỳ chỉnh", "Custom paintings"),
        ["F.Paintings.Sub"] = ("paintings.yml, item painting_variant, textures/painting", "paintings.yml, painting_variant items, textures/painting"),
        ["F.MusicDiscs"] = ("Đĩa nhạc tuỳ chỉnh", "Custom music discs"),
        ["F.MusicDiscs.Sub"] = ("Item jukebox_playable và phần jukebox_playable của sounds.yml", "jukebox_playable items and the jukebox_playable part of sounds.yml"),
        ["F.Dialogs"] = ("Hộp thoại", "Dialogs"),
        ["F.Dialogs.Sub"] = ("Thư mục dialogs/", "The dialogs/ folder"),
        ["F.NotInSource"] = ("Thư mục vừa quét không có", "Not in the scanned folder"),
        ["F.NeedsItems"] = ("cần bật Item", "needs Items"),
        ["F.NeedsItemsSounds"] = ("cần bật Item và Âm thanh", "needs Items and Sounds"),
        ["F.Docs"] = ("Tài liệu Nexo: {0}", "Nexo docs: {0}"),
        ["F.SelectAll"] = ("Chọn tất cả", "Select all"),
        ["F.SelectNone"] = ("Bỏ chọn", "Select none"),
        ["F.Summary"] = ("{0}/{1} mục bật", "{0}/{1} on"),

        ["Cat.Items"] = ("Item", "Items"),
        ["Cat.Glyphs"] = ("Glyph / font_images", "Glyphs / font_images"),
        ["Cat.Recipes"] = ("Công thức chế tạo", "Recipes"),
        ["Cat.ResourcePack"] = ("Resource pack", "Resource pack"),
        ["Cat.Settings"] = ("Cài đặt & tin nhắn", "Settings & messages"),
        ["Cat.Armor"] = ("Giáp tuỳ chỉnh", "Custom armor"),
        ["Cat.Furniture"] = ("Nội thất", "Furniture"),
        ["Cat.Blocks"] = ("Block", "Blocks"),
        ["Cat.PlainItems"] = ("Vật phẩm", "Plain items"),

        // ---- pack checks
        ["C.Folder"] = ("Thư mục Nexo", "Nexo folder"),
        ["C.Run"] = ("Kiểm tra", "Check"),
        ["C.FixAll"] = ("Tự sửa tất cả", "Auto-fix all"),
        ["C.Fix"] = ("Tự sửa", "Auto-fix"),
        ["C.OpenFile"] = ("Mở file", "Open file"),
        ["C.All"] = ("Tất cả", "All"),
        ["C.Errors"] = ("Lỗi", "Errors"),
        ["C.Warnings"] = ("Cảnh báo", "Warnings"),
        ["C.Infos"] = ("Thông tin", "Info"),
        ["C.Problems"] = ("vấn đề", "issues"),
        ["C.Summary"] = ("{0} model · {1} file item config · {2} pack", "{0} models · {1} item config files · {2} packs"),
        ["C.What"] = ("Dùng để làm gì\nĐọc thư mục Nexo đã chuyển và tìm lỗi Nexo sẽ báo khi nạp: thiếu model hoặc texture, JSON hỏng, đường dẫn sai, item trỏ tới model không có.\n\nCách làm\n1. Chọn thư mục Nexo (tự điền sau mỗi lần chuyển đổi).\n2. Bấm Kiểm tra.\n3. Bấm Tự sửa ở từng dòng, hoặc Tự sửa tất cả.\n\nVì sao cần\nTìm lỗi trên máy nhanh hơn tải lên server rồi vào game thử. Không file nào bị đổi cho tới khi bạn bấm Tự sửa. Bấm Lỗi sửa được để xem app sửa được những gì.", "What it does\nReads a converted Nexo folder and finds what Nexo would complain about on load: missing models or textures, broken JSON, wrong paths, items pointing at missing models.\n\nHow\n1. Choose the Nexo folder (filled in after each conversion).\n2. Press Check.\n3. Press Auto-fix on a row, or Auto-fix all.\n\nWhy\nFinding problems here is faster than uploading and testing in game. No file changes until you press Auto-fix. What can be fixed lists everything the app repairs."),
        ["C.NotRun"] = ("Chọn thư mục Nexo rồi bấm Kiểm tra", "Choose a Nexo folder and press Check"),
        ["C.Clean"] = ("Không phát hiện vấn đề nào", "No issues found"),
        ["C.Fixed"] = ("Đã sửa {0} file model", "Fixed {0} model file(s)"),
        ["C.ClientTitle"] = ("Minecraft của server", "Server's Minecraft"),
        ["C.ClientHint"] = ("Chọn file jar server mà người chơi vào (Leaf/Paper/vanilla, tải về được): app đọc phiên bản Minecraft của nó, tải jar client cùng phiên bản từ Mojang (một lần) rồi kiểm pack.zip Nexo đã build: model, texture, font thiếu và định nghĩa item vanilla bị mất trường. Jar này cũng dùng khi chuyển đổi để chép định nghĩa item vanilla đầy đủ (trim giáp, cung kéo…). Server không báo được các lỗi này.", "Choose the server jar players join (Leaf/Paper/vanilla, downloadable): the app reads its Minecraft version, downloads the client jar of that version from Mojang (once) and checks the pack.zip Nexo built: missing models, textures, font images and vanilla item definitions that lost fields. Converting also uses it to copy full vanilla item definitions (armor trims, bow pulling…). The server cannot report these."),
        ["C.ServerJar"] = ("Jar server mà người chơi vào", "Server jar players join"),
        ["C.ServerJarBad"] = ("File này không phải jar server Minecraft (không có version.json)", "This is not a Minecraft server jar (no version.json)"),
        ["C.ClientServer"] = ("Kiểm pack.zip trên server", "Check pack.zip on the server"),
        ["C.ClientZip"] = ("Chọn pack.zip…", "Choose pack.zip…"),
        ["C.ClientSummary"] = ("{0} model · {1} định nghĩa item · Minecraft {2} (server)", "{0} models · {1} item definitions · Minecraft {2} (server)"),
        ["C.ClientNoJar"] = ("Chưa chọn jar server: bấm nút thư mục cạnh ô Jar server và chọn file .jar của server", "No server jar: use the folder button next to Server jar and choose the server's .jar"),
        ["C.NoFolder"] = ("Thư mục không tồn tại", "Folder does not exist"),
        ["C.TabFolder"] = ("Thư mục", "Folder"),
        ["C.TabLog"] = ("Log server", "Server log"),

        // ---- pack checks › server log
        ["L.Title"] = ("Log server (Nexo)", "Server log (Nexo)"),
        ["L.Problems"] = ("lỗi do app", "app problems"),
        ["L.NotRun"] = ("Chạy /nexo reload all trên server rồi bấm Lấy log từ server, hoặc mở / kéo thả file log vào đây", "Run /nexo reload all on the server, then press Fetch server log, or open / drop a log file here"),
        ["L.Summary"] = ("Dòng {0}–{1} · từ: {2}", "Lines {0}–{1} · from: {2}"),
        ["L.FromStart"] = ("đầu file (không thấy lần bật/reload Nexo)", "start of file (no Nexo enable/reload found)"),
        ["L.Fetch"] = ("Lấy log từ server", "Fetch server log"),
        ["L.OpenLog"] = ("Mở file log", "Open log file"),
        ["L.Site"] = ("Site NixSCP", "NixSCP site"),
        ["L.RemotePath"] = ("Đường dẫn log trên server", "Log path on the server"),
        ["L.LoadSites"] = ("Tải lại danh sách site", "Reload sites"),
        ["L.Hint"] = ("Chỉ đọc phần log từ lần bật Nexo hoặc /nexo reload gần nhất. Lỗi được đối chiếu với manifest của thư mục Nexo ở tab Thư mục.", "Only the part since the last Nexo enable or /nexo reload is read. Problems are matched against the manifest of the Nexo folder in the Folder tab."),
        ["L.Fetching"] = ("Đang tải {0}…", "Downloading {0}…"),
        ["L.Fetched"] = ("Đã tải {0} lúc {1}", "Downloaded {0} at {1}"),
        ["L.App"] = ("Do app tạo", "Made by the app"),
        ["L.Stale"] = ("File cũ cần xoá", "Old files to delete"),
        ["L.Ignored"] = ("Bỏ qua", "Ignored"),
        ["L.WholeLog"] = ("Đọc cả file", "Whole file"),
        ["L.CopyStale"] = ("Chép đường dẫn file cũ", "Copy old file paths"),
        ["L.Copied"] = ("Đã chép {0} đường dẫn: xoá các file này trên panel", "Copied {0} path(s): delete these files on the panel"),
        ["L.ViewLog"] = ("Xem file log", "View log file"),
        ["L.CopyLine"] = ("Chép dòng log", "Copy log line"),
        ["L.Show"] = ("Hiện", "Show"),
        ["L.Hide"] = ("Ẩn", "Hide"),
        ["L.Clean"] = ("Không còn lỗi nào do app tạo", "No problems from files the app made"),
        ["L.NoManifest"] = ("Thư mục Nexo ở tab Thư mục không có manifest (.nexoconverter/manifest.json): không phân biệt được lỗi do app. Chọn thư mục đầu ra của lần chuyển đổi.", "The Nexo folder in the Folder tab has no manifest (.nexoconverter/manifest.json), so app problems cannot be told apart. Choose the output folder of a conversion."),

        // ---- push
        ["P.Title"] = ("NixSCP", "NixSCP"),
        ["P.Sub"] = ("Tải file qua NixSCP Agent Access — mật khẩu luôn nằm trong NixSCP", "Upload through NixSCP Agent Access — passwords stay inside NixSCP"),
        ["P.Exe"] = ("NixSCP (nixscp.exe)", "NixSCP (nixscp.exe)"),
        ["P.Site"] = ("Site", "Site"),
        ["P.LoadSites"] = ("Tải danh sách site", "Load sites"),
        ["P.Remote"] = ("Thư mục trên server", "Remote folder"),
        ["P.Local"] = ("Thư mục Nexo cục bộ", "Local Nexo folder"),
        ["P.UseLast"] = ("Lần chạy gần nhất", "Last run"),
        ["P.PickLocal"] = ("Chọn thư mục…", "Choose folder…"),
        ["P.Merge"] = ("Gộp converter.yml, sounds.yml", "Merge converter.yml, sounds.yml"),
        ["P.Upload"] = ("Tải lên", "Upload"),
        ["P.BadRemote"] = ("Thư mục trên server phải có dạng /plugins/Nexo", "The remote folder must look like /plugins/Nexo"),
        ["P.Confirm"] = ("Tải {0:N0} file lên server?\n\nSite: {1}\nThư mục: {2}\n\nFile trùng tên trên server sẽ bị ghi đè.", "Upload {0:N0} file(s) to the server?\n\nSite: {1}\nFolder: {2}\n\nFiles with the same name on the server are overwritten."),
        ["P.Retry"] = ("Thử lại file lỗi", "Retry failed"),
        ["P.Files"] = ("{0:N0}/{1:N0} file được chọn · {2}", "{0:N0}/{1:N0} files selected · {2}"),
        ["P.NoFiles"] = ("Chưa có file. Hãy chạy chuyển đổi hoặc chọn một thư mục Nexo.", "No files yet. Run a conversion or choose a Nexo folder."),
        ["P.Reminder"] = ("Sau khi tải lên, chạy /nexo reload all trên server.", "After uploading, run /nexo reload all on the server."),
        ["P.Done"] = ("Đã tải {0} file · {1} lỗi", "Uploaded {0} files · {1} failed"),
        ["P.Finished"] = ("Tải lên hoàn tất · {0} file. Vào game chạy /nexo reload all", "Upload complete · {0} files. Run /nexo reload all in game"),
        ["P.FinishedErrors"] = ("Tải lên xong nhưng có lỗi · {0} file thành công, {1} file lỗi (bấm Thử lại file lỗi)", "Upload finished with errors · {0} ok, {1} failed (press Retry failed)"),
        ["P.Cancelled"] = ("Đã huỷ tải lên · {0}/{1} file đã tải", "Upload cancelled · {0}/{1} files uploaded"),
        ["P.NoSite"] = ("Hãy chọn site", "Please choose a site"),
        ["P.ExeMissing"] = ("Không tìm thấy nixscp.exe", "nixscp.exe not found"),
        ["P.SitesLoaded"] = ("Đã tải {0} site", "Loaded {0} sites"),
        ["P.Status.Pending"] = ("Chờ", "Pending"),
        ["P.Status.Uploading"] = ("Đang tải", "Uploading"),
        ["P.Status.Done"] = ("Xong", "Done"),
        ["P.Status.Failed"] = ("Lỗi", "Failed"),
        ["P.Status.Merged"] = ("Đã gộp", "Merged"),
        ["P.Security"] = ("Ứng dụng không bao giờ đọc cấu hình NixSCP hay hỏi mật khẩu.", "This app never reads NixSCP's configuration or asks for passwords."),

        // ---- history
        ["H.Title"] = ("Lịch sử", "History"),
        ["H.Sub"] = ("Các lần chuyển đổi trước đây", "Previous conversion runs"),
        ["H.Empty"] = ("Chưa có lần chạy nào", "No runs yet"),
        ["H.OpenOutput"] = ("Mở đầu ra", "Open output"),
        ["H.Rescan"] = ("Quét lại nguồn", "Rescan input"),
        ["H.Delete"] = ("Xoá", "Delete"),
        ["H.ClearAll"] = ("Xoá tất cả", "Clear all"),
        ["H.Line"] = ("{0:N0} file · {1:N0} bỏ qua · {2:N0} cảnh báo · {3:N0} lỗi · {4}", "{0:N0} files · {1:N0} skipped · {2:N0} warnings · {3:N0} errors · {4}"),
        ["H.Status.ok"] = ("Thành công", "Succeeded"),
        ["H.Status.errors"] = ("Xong, có lỗi", "Finished with errors"),
        ["H.Status.cancelled"] = ("Đã huỷ", "Cancelled"),
        ["H.Status.failed"] = ("Thất bại", "Failed"),

        // ---- settings
        ["S.Title"] = ("Cài đặt", "Settings"),
        ["S.Sub"] = ("Ngôn ngữ, giao diện, cập nhật và giấy phép", "Language, appearance, updates and licenses"),
        ["S.Appearance"] = ("Giao diện", "Appearance"),
        ["S.Language"] = ("Ngôn ngữ", "Language"),
        ["S.Theme"] = ("Chủ đề", "Theme"),
        ["S.Light"] = ("Sáng", "Light"),
        ["S.Dark"] = ("Tối", "Dark"),
        ["S.Data"] = ("Dữ liệu", "Data"),
        ["S.SettingsFile"] = ("File cài đặt", "Settings file"),
        ["S.AboutText"] = ("Chuyển thư mục plugin ItemsAdder / Oraxen sang định dạng Nexo.", "Converts ItemsAdder / Oraxen plugin folders into Nexo format."),
        ["S.Credits"] = ("Dựa trên converter của Nexo {0}", "Based on Nexo {0} converter"),

        // ---- nexo jar
        ["J.Card"] = ("Plugin Nexo (.jar) & đối chiếu", "Nexo plugin (.jar) & comparison"),
        ["J.Pick"] = ("Chọn nexo.jar…", "Choose nexo.jar…"),
        ["J.ResetBtn"] = ("Dùng bản tích hợp", "Use built-in"),
        ["J.BuiltIn"] = ("Đang dùng Nexo {0} (tích hợp sẵn)", "Using Nexo {0} (built-in)"),
        ["J.BuiltInSub"] = ("Chưa nạp file jar nào. Nạp file nexo-x.y.z.jar mới để app đọc phiên bản, converter.yml mặc định và kiểm tra converter của Nexo có thay đổi không.", "No jar loaded. Load a newer nexo-x.y.z.jar so the app reads its version, default converter.yml and checks whether Nexo's converter changed."),
        ["J.Loaded"] = ("Đang dùng Nexo {0} · {1}", "Using Nexo {0} · {1}"),
        ["J.Same"] = ("Converter giống hệt bản {0} mà app đã port → kết quả chuyển đổi tương thích hoàn toàn.", "Converter is identical to the {0} version this app ports → output is fully compatible."),
        ["J.Changed"] = ("Converter khác bản {0}: {1} chuỗi mới, {2} chuỗi bị bỏ, {3} class thay đổi. converter.yml và phiên bản đã được cập nhật; phần logic thay đổi (danh sách bên dưới) cần cập nhật code app.", "Converter differs from {0}: {1} new strings, {2} removed, {3} class changes. converter.yml and version were updated; the changed logic (list below) needs an app code update."),
        ["J.Help"] = ("Có thể kéo-thả file .jar vào cửa sổ. Khi chuyển đổi, app không chạy code Java: file jar cho biết phiên bản, converter.yml mặc định và converter có thay đổi không. Muốn chạy chính converter trong jar để so kết quả, dùng mục Đối chiếu bên dưới.", "You can also drop a .jar on the window. Converting never runs Java code: the jar provides the version, default converter.yml and whether the converter changed. To run the jar's own converter and compare results, use the reference check below."),
        ["J.ChangedNoDetail"] = ("Converter của bản này khác mọi phiên bản app đã biết (đang dùng hồ sơ gần nhất: Nexo {0}). Chạy Đối chiếu bên dưới để xem kết quả còn khớp không.", "This version's converter differs from every version the app knows (using the nearest profile: Nexo {0}). Run the reference check below to see whether the output still matches."),
        ["R.Section"] = ("Đối chiếu với converter gốc của Nexo", "Compare with Nexo's own converter"),
        ["R.Sub"] = ("Xem app có chuyển giống hệt plugin Nexo hay không.", "Shows whether the app converts exactly like the Nexo plugin."),
        ["R.Guide"] = ("Dùng để làm gì?\nKhi Nexo ra bản mới, converter bên trong nó có thể đổi. Đối chiếu cho biết app còn chuyển giống Nexo không. Dùng bình thường (chuyển pack, đẩy lên server) thì không cần chạy.\n\nCách làm:\n1. Nạp nexo.jar ở phần phía trên (file plugin Nexo bạn dùng trên server).\n2. Bấm Duyệt… và chọn một pack nguồn chưa chuyển: thư mục ItemsAdder (có contents/), thư mục Oraxen (có items/), hoặc file .zip chứa chúng. Pack nhỏ chạy nhanh hơn. Không chọn thư mục Nexo đã chuyển.\n3. Bật \"Tôi đồng ý Minecraft EULA\" (cần để chạy server thử).\n4. Bấm Đối chiếu. Lần đầu app hỏi tải Java và Paper (~100 MB), mất vài phút; các lần sau nhanh hơn.\n\nKết quả:\n• \"Khớp với converter của Nexo\": mọi thứ ổn.\n• Có \"khác biệt thật\": danh sách bên dưới ghi file nào khác; bấm \"Mở thư mục kết quả\" để xem hai bản. Hãy báo lại cho tác giả app.\n\nServer thử chạy offline trên máy bạn, không ai vào được và không đụng tới server thật.", "What is it for?\nWhen Nexo releases a new version, its built-in converter may change. The comparison tells you whether the app still converts like Nexo. You don't need it for normal use (converting packs, pushing to the server).\n\nSteps:\n1. Load nexo.jar in the \"Nexo plugin\" section above (the Nexo plugin file you use on the server).\n2. Click Browse… and pick an unconverted source pack: an ItemsAdder folder (with contents/), an Oraxen folder (with items/), or a .zip containing them. Smaller packs run faster. Don't pick an already converted Nexo folder.\n3. Turn on \"I accept the Minecraft EULA\" (needed to run the test server).\n4. Click Compare. The first time, the app asks to download Java and Paper (~100 MB) and takes a few minutes; later runs are faster.\n\nResult:\n• \"Matches Nexo's converter\": all good.\n• \"Real differences\": the list below shows which files differ; click \"Open result folder\" to see both versions. Please report it to the app's author.\n\nThe test server runs offline on your PC; nobody can join and your real server is not touched."),
        ["R.Input"] = ("Thư mục hoặc .zip cần đối chiếu (có ItemsAdder / Oraxen)", "Folder or .zip to compare (with ItemsAdder / Oraxen)"),
        ["R.Jar"] = ("Converter dùng để đối chiếu: Nexo {0} ({1})", "Converter used for the comparison: Nexo {0} ({1})"),
        ["R.NoJar"] = ("Chưa nạp nexo.jar: hãy nạp ở phía trên.", "No nexo.jar loaded: load one above."),
        ["R.Eula"] = ("Tôi đồng ý Minecraft EULA (bắt buộc để chạy server thử)", "I accept the Minecraft EULA (required to run the test server)"),
        ["R.EulaLink"] = ("Đọc EULA", "Read the EULA"),
        ["R.Run"] = ("Đối chiếu", "Compare"),
        ["R.Cancel"] = ("Huỷ", "Cancel"),
        ["R.OpenResult"] = ("Mở thư mục kết quả", "Open result folder"),
        ["R.DlAsk"] = ("Lần đối chiếu đầu tiên cần tải:\n{0}\n\nSau đó Paper tự tải server Minecraft (~55 MB) và Nexo tải thư viện của nó (~20 MB). Tất cả được lưu ở:\n{1}\n\nTải về và tiếp tục?", "The first comparison needs to download:\n{0}\n\nPaper then downloads the Minecraft server (~55 MB) and Nexo its libraries (~20 MB). Everything is stored in:\n{1}\n\nDownload and continue?"),
        ["R.DlJava"] = ("• Java {0} (Eclipse Temurin JRE, khoảng {1} MB)", "• Java {0} (Eclipse Temurin JRE, about {1} MB)"),
        ["R.DlPaper"] = ("• Paper {0} (khoảng {1} MB)", "• Paper {0} (about {1} MB)"),
        ["R.Running"] = ("Đang đối chiếu… lần đầu có thể mất vài phút.", "Comparing… the first run can take a few minutes."),
        ["R.NothingToCompare"] = ("Không có thư mục ItemsAdder / Oraxen nào để đối chiếu.", "No ItemsAdder / Oraxen folder to compare."),
        ["R.AllSame"] = ("Khớp với converter của Nexo {0}: không có khác biệt thật.", "Matches Nexo {0}'s converter: no real differences."),
        ["R.Problems"] = ("Có {0} khác biệt thật, xem danh sách bên dưới.", "{0} real difference(s), see the list below."),
        ["R.Cancelled"] = ("Đã huỷ.", "Cancelled."),
        ["R.Failed"] = ("Lỗi: {0}", "Error: {0}"),
        ["R.RootLine"] = ("{0}: {1} giống hệt, {2} khác biệt đã biết, {3} khác biệt thật ({4})", "{0}: {1} identical, {2} known differences, {3} real differences ({4})"),
        ["R.Known.converter-yml-merged"] = ("Nexo gộp vào converter.yml mặc định, nội dung giống", "Nexo merged it into its default converter.yml, same content"),
        ["R.Known.nexo-own-files"] = ("file riêng của Nexo, converter không tạo", "Nexo's own file, not written by the converter"),
        ["R.Known.skipped-existing"] = ("Nexo bỏ qua vì đã có file cùng tên", "Nexo skipped it because its own file exists"),
        ["R.Known.load-time-item-rewrite"] = ("Nexo ghi lại khi nạp item, nội dung tương đương", "Nexo rewrote it while loading items, same content"),
        ["R.Different"] = ("nội dung khác", "content differs"),
        ["R.OnlyApp"] = ("chỉ app tạo ra", "only the app wrote it"),
        ["R.OnlyNexo"] = ("chỉ Nexo tạo ra", "only Nexo wrote it"),
        ["J.ImportedSame"] = ("Đã nạp Nexo {0} — converter không đổi", "Loaded Nexo {0} — converter unchanged"),
        ["J.ImportedChanged"] = ("Đã nạp Nexo {0} — converter có thay đổi, xem Cài đặt", "Loaded Nexo {0} — converter changed, see Settings"),
        ["J.Reset"] = ("Đã chuyển về Nexo {0} tích hợp", "Switched back to built-in Nexo {0}"),
        ["J.Failed"] = ("Không đọc được file jar: {0}", "Could not read the jar: {0}"),

        // ---- help
        ["Help.Title"] = ("Hướng dẫn sử dụng", "User guide"),
        ["Help.Quick.T"] = ("Convert Pack", "Convert Pack"),
        ["Help.Quick.B"] = (
            "• Kéo thả thư mục hoặc file .zip vào cửa sổ, hoặc bấm Chọn nguồn… (chọn file .zip, hoặc mở thư mục rồi bấm Dùng thư mục này). Có thể chọn cả thư mục chứa nhiều pack, app tự mở các file .zip bên trong.\n" +
            "• App quét và chia theo nhóm: Item, Giáp, Nội thất, Glyph, Công thức, Model & texture… Nội dung chuyển đổi (trong Tuỳ chọn) quyết định nhóm nào được quét: nhóm tắt sẽ ẩn và không được chuyển. Bỏ tích nhóm hoặc từng file không muốn chuyển.\n" +
            "• Chọn thư mục Đầu ra (không được nằm trong thư mục nguồn). App tạo thư mục Nexo bên trong, cấu trúc giống plugins/Nexo trên server.\n" +
            "• Bấm Chuyển đổi, theo dõi tiến trình; có thể Huỷ giữa chừng. Xong thì bấm Nhật ký trong thẻ kết quả để xem chi tiết. Quét lại khi bạn sửa file nguồn.",
            "• Drop a folder or .zip onto the window, or press Choose source… (pick a .zip, or open a folder and press Use this folder). A folder holding many packs works too, .zip files inside are opened automatically.\n" +
            "• The scan groups everything into Items, Armor, Furniture, Glyphs, Recipes, Models & textures… Content to convert (in Options) decides which groups are scanned: a switched-off group is hidden and not converted. Untick groups or single files you don't want.\n" +
            "• Choose an Output folder (not inside the input). A Nexo folder is created in it with the same layout as plugins/Nexo on the server.\n" +
            "• Press Convert and follow the progress; you can Cancel. When it is done, press Log in the result card for the details. Use Rescan after editing the source."),
        ["Help.Formats.T"] = ("Định dạng được nhận diện", "Supported inputs"),
        ["Help.Formats.B"] = (
            "• ItemsAdder: thư mục ItemsAdder (contents/), hoặc thư mục namespace có configs/ + resourcepack/.\n" +
            "• Oraxen: thư mục có items/ và pack/.\n" +
            "• Nexo: thư mục Nexo có sẵn trong pack được chép nguyên trạng.\n" +
            "• Resource pack thuần (chỉ có assets/ models, textures — như pack MMOItems/ModelEngine): mỗi model thành một item Nexo, giữ material và số custom_model_data (trong Components).\n" +
            "• Pack có nhiều bản (ItemsAdder + Oraxen, Current/Old Version…): app chỉ giữ một bản (ưu tiên Nexo › ItemsAdder › Oraxen › resource pack), các bản còn lại hiện là \"bỏ qua (trùng…)\".\n" +
            "• Pack mob (MythicMobs, ModelEngine, .bbmodel): cài ở tab Convert Mob Pack.\n• Thêm item vào MMOItems: tab Convert MMOItems.\n• Pack viết cho MMOItems, cosmetics: chưa hỗ trợ, app sẽ báo đã thấy gì.",
            "• ItemsAdder: an ItemsAdder folder (contents/) or a namespace folder with configs/ + resourcepack/.\n" +
            "• Oraxen: a folder with items/ and pack/.\n" +
            "• Nexo: a Nexo folder shipped with the pack is copied unchanged.\n" +
            "• Plain resource pack (assets/ only — models, textures, e.g. MMOItems/ModelEngine packs): each model becomes a Nexo item keeping its material and custom_model_data number (in Components).\n" +
            "• Packs shipped several times (ItemsAdder + Oraxen, Current/Old Version…): only one copy is kept (Nexo › ItemsAdder › Oraxen › resource pack), the others show as \"skipped (same as…)\".\n" +
            "• Mob packs (MythicMobs, ModelEngine, .bbmodel): install them on the Convert Mob Pack tab.\n• Add items to MMOItems: Convert MMOItems tab.\n• Packs made for MMOItems or cosmetics plugins: not supported, the app tells you what it found."),
        ["Help.Options.T"] = ("Tuỳ chọn chuyển đổi", "Conversion options"),
        ["Help.Options.B"] = (
            "• Sửa lỗi converter của Nexo: dùng cách xử lý đúng ở những chỗ converter Nexo bị lỗi (mũ, giáp, âm thanh…). Tắt để ra kết quả y hệt plugin.\n" +
            "• Làm sạch model JSON: sửa parent/texture không hợp lệ khiến Nexo bỏ qua model.\n" +
            "• Tạo Nexo.zip: nén thư mục đầu ra thành một file.\n" +
            "• Khi file đã tồn tại: Bỏ qua (giữ file cũ), Ghi đè, hoặc Tự đổi tên — file .yml trùng được lưu thành ten_1.yml, ten_2.yml…; file giống hệt bị bỏ qua; texture/model giữ bản cũ.",
            "• Fix Nexo converter bugs: use the intended behaviour where Nexo's converter is buggy (hats, armor, sounds…). Off = exactly the plugin's output.\n" +
            "• Sanitize model JSON: repair invalid parent/texture keys that make Nexo drop models.\n" +
            "• Create Nexo.zip: also pack the output folder into one file.\n" +
            "• When a file already exists: Skip (keep the old file), Overwrite, or Auto-rename — conflicting .yml files are saved as name_1.yml, name_2.yml…; identical files are skipped; textures/models keep the old file."),
        ["Help.Check.T"] = ("Kiểm tra pack", "Pack checks"),
        ["Help.Check.B"] = (
            "• Chọn thư mục Nexo (tự điền sau mỗi lần chuyển đổi) rồi bấm Kiểm tra.\n" +
            "• App tìm JSON hỏng, key Minecraft sai, texture/model bị thiếu và item config trỏ tới model không tồn tại. Lọc theo Lỗi / Cảnh báo / Thông tin.\n" +
            "• Bấm Tự sửa ở từng dòng hoặc Tự sửa tất cả; Mở file để xem chỗ lỗi.\n" +
            "• Tab Log server: chạy /nexo reload all trên server, bấm Lấy log từ server (qua NixSCP) hoặc kéo thả file log. Lỗi được chia thành Do app tạo / File cũ cần xoá (xoá trên panel) / Bỏ qua (pack khác, lỗi riêng của Nexo).",
            "• Choose a Nexo folder (filled in after each conversion) and press Check.\n" +
            "• Finds broken JSON, invalid Minecraft keys, missing textures/models and item configs pointing at missing models. Filter by Errors / Warnings / Info.\n" +
            "• Press Auto-fix on a row or Auto-fix all; Open file to see the problem.\n" +
            "• Server log tab: run /nexo reload all on the server, press Fetch server log (through NixSCP) or drop a log file. Problems are split into Made by the app / Old files to delete (delete them on the panel) / Ignored (other packs, Nexo's own issues)."),
        ["Help.Push.T"] = ("Đẩy lên server", "Push to server"),
        ["Help.Push.B"] = (
            "• Cần mở NixSCP (bật Agent Access) và đặt đường dẫn nixscp.exe trong Cài đặt. App không đọc mật khẩu hay cấu hình NixSCP.\n" +
            "• Chọn Site, kiểm tra Thư mục trên server (mặc định /plugins/Nexo). Danh sách file lấy từ Lần chạy gần nhất, hoặc bấm Chọn thư mục… để dùng thư mục Nexo khác.\n" +
            "• Bật Gộp converter.yml để giữ changedItemIds đang có trên server.\n" +
            "• Bấm Tải lên; khi xong sẽ hiện khung \"Tải lên hoàn tất\". File lỗi có thể bấm Thử lại file lỗi. Cuối cùng vào game chạy /nexo reload all.",
            "• NixSCP must be running (Agent Access on) and nixscp.exe set in Settings. The app never reads NixSCP passwords or configuration.\n" +
            "• Choose a Site and check the Remote folder (default /plugins/Nexo). Files come from the Last run, or press Choose folder… for another Nexo folder.\n" +
            "• Keep Merge converter.yml on to keep the server's changedItemIds.\n" +
            "• Press Upload; an \"Upload complete\" banner appears at the end. Use Retry failed for failed files. Then run /nexo reload all in game."),
        ["Help.History.T"] = ("Lịch sử", "History"),
        ["Help.History.B"] = (
            "• Mỗi lần chuyển đổi được lưu: nguồn, đầu ra, số file, cảnh báo, lỗi, thời gian.\n" +
            "• Mở đầu ra để mở thư mục kết quả, Quét lại nguồn để chạy lại, Xoá để bỏ một mục.",
            "• Every conversion is saved: input, output, file count, warnings, errors, duration.\n" +
            "• Open output opens the result folder, Rescan input runs it again, Delete removes an entry."),
        ["Help.Settings.T"] = ("Tiện ích & Cài đặt", "Utilities & Settings"),
        ["Help.Settings.B"] = (
            "• Tiện ích: cài PackSquash, LobFile, Text Effects by Akis vào server (NixSCP) hoặc thư mục Nexo; mỗi thẻ có ghi chú tác dụng.\n" +
            "• Cài đặt: ngôn ngữ (Tiếng Việt / English), giao diện Sáng / Tối, cỡ chữ, cập nhật. Các mục dưới đây nằm trong Tiện ích.\n" +
            "• Server (NixSCP): đường dẫn nixscp.exe và thư mục mặc định trên server.\n" +
            "• Plugin Nexo (.jar): khi Nexo ra bản mới, chọn file nexo-x.y.z.jar (hoặc kéo thả .jar vào cửa sổ). App đọc phiên bản, converter.yml mặc định và báo converter của Nexo có thay đổi so với bản app đang dùng không. Dùng bản tích hợp để quay lại.\n" +
            "• Dữ liệu: mở thư mục cài đặt, xoá lịch sử.",
            "• Utilities: install PackSquash, LobFile and Text Effects by Akis on the server (NixSCP) or into a Nexo folder; each card says what it does.\n" +
            "• Settings: language (Tiếng Việt / English), Light / Dark theme, UI size, updates. The items below are on the Utilities page.\n" +
            "• Server (NixSCP): nixscp.exe path and default remote folder.\n" +
            "• Nexo plugin (.jar): when Nexo releases a new version, choose its nexo-x.y.z.jar (or drop the .jar on the window). The app reads its version and default converter.yml and reports whether Nexo's converter changed. Use built-in to go back.\n" +
            "• Data: open the settings folder, clear history."),
        ["Help.Tips.T"] = ("Mẹo", "Tips"),
        ["Help.Tips.B"] = (
            "• Thư mục nguồn không bao giờ bị sửa; app làm việc trên bản sao.\n" +
            "• Giữ file converter.yml trên server: Nexo dùng changedItemIds để đổi item cũ trong thế giới sang id mới.\n" +
            "• Cảnh báo \"duplicate Item-ID\" nghĩa là hai item trùng id, item sau được đổi thành <namespace>_<id>.\n" +
            "• Nhấn Esc hoặc bấm ra ngoài để đóng hướng dẫn.",
            "• The source folder is never modified; the app works on a copy.\n" +
            "• Keep converter.yml on the server: Nexo uses changedItemIds to move old items in your worlds to their new ids.\n" +
            "• A \"duplicate Item-ID\" warning means two items share an id; the later one becomes <namespace>_<id>.\n" +
            "• Press Esc or click outside to close this guide."),

        // ---- donate
        ["Nav.Donate"] = ("Donate", "Donate"),
        ["Nav.License"] = ("Giấy phép sử dụng", "License"),
        ["Don.Title"] = ("Donate", "Donate"),
        ["Don.Sub"] = ("Cảm ơn bạn đã ủng hộ Nexo Converter!", "Thanks for supporting Nexo Converter!"),
        ["Don.Noodle"] = ("Tặng gói mỳ tôm", "Buy me instant noodles"),
        ["Don.Coffee"] = ("Tặng ly cà phê", "Buy me a coffee"),
        ["Don.Pho"] = ("Tặng bát phở", "Buy me a bowl of pho"),
        ["Don.Buffet"] = ("Tặng bữa buffet", "Buy me a buffet"),
        ["Don.Scan"] = ("Quét mã bằng app ngân hàng", "Scan with any banking app"),
        ["Don.Bank"] = ("Ngân hàng", "Bank"),
        ["Don.Account"] = ("Số tài khoản", "Account number"),
        ["Don.Holder"] = ("Chủ tài khoản", "Account holder"),
        ["Don.Content"] = ("Nội dung", "Transfer note"),
        ["Common.Copy"] = ("Sao chép", "Copy"),
        ["Common.Copied"] = ("Đã sao chép: {0}", "Copied: {0}"),

        // ---- ui scale
        ["S.UiScale"] = ("Kích cỡ giao diện", "Interface size"),
        ["S.UiScaleSub"] = ("Phím tắt: Ctrl + =  /  Ctrl + -  /  Ctrl + 0", "Shortcuts: Ctrl + =  /  Ctrl + -  /  Ctrl + 0"),

        // ---- updates
        ["Upd.Section"] = ("Cập nhật", "Updates"),
        ["Upd.Current"] = ("Phiên bản hiện tại", "Current version"),
        ["Upd.Check"] = ("Kiểm tra cập nhật", "Check for updates"),
        ["Upd.Checking"] = ("Đang kiểm tra…", "Checking…"),
        ["Upd.UpToDate"] = ("Bạn đang dùng bản mới nhất ({0})", "You're up to date ({0})"),
        ["Upd.Available"] = ("Có bản mới {0}", "New version {0} available"),
        ["Upd.Error"] = ("Không kiểm tra được cập nhật: {0}", "Couldn't check for updates: {0}"),
        ["Upd.NewVersion"] = ("Bản mới {0}", "New version {0}"),
        ["Upd.Update"] = ("Cập nhật", "Update"),
        ["Upd.YouHave"] = ("Bạn đang dùng bản {0}", "You have version {0}"),
        ["Upd.WhatsNew"] = ("CÓ GÌ MỚI", "WHAT'S NEW"),
        ["Upd.Details"] = ("Xem chi tiết trên GitHub", "See details on GitHub"),
        ["Upd.Later"] = ("Để sau", "Later"),
        ["Upd.Now"] = ("Cập nhật ngay", "Update now"),
        ["Upd.DownloadingShort"] = ("Đang tải…", "Downloading…"),
        ["Upd.Downloading"] = ("Đang tải {0}%", "Downloading {0}%"),
        ["Upd.Restart"] = ("Khởi động lại để cập nhật", "Restart to update"),
        ["Upd.Notes"] = ("Xem ghi chú phát hành", "View release notes"),
        ["Upd.AutoCheck"] = ("Tự động kiểm tra cập nhật", "Check for updates automatically"),
        ["Upd.AutoCheckSub"] = ("Kiểm tra GitHub Releases mỗi lần mở app, có bản mới thì hiện thông báo", "Checks GitHub Releases every time the app starts and shows a notice when a new version is out"),
        ["Upd.AutoInstall"] = ("Tự động tải bản cập nhật", "Download updates automatically"),
        ["Upd.AutoInstallSub"] = ("Tải sẵn bản mới ở chế độ nền, sau đó chỉ cần bấm \"Khởi động lại để cập nhật\"", "Downloads new versions in the background, then just click \"Restart to update\""),
        ["Upd.Busy"] = ("App đang chuyển đổi, tải lên hoặc cài đặt. Đợi xong rồi hãy cập nhật.", "A conversion, upload or install is running. Update when it is done."),
        ["Close.Busy"] = ("App đang chuyển đổi, tải lên hoặc cài đặt. Đóng bây giờ sẽ dừng giữa chừng.\n\nVẫn đóng?", "A conversion, upload or install is running. Closing now stops it halfway.\n\nClose anyway?"),
        ["Upd.DownloadFailed"] = ("Tải bản cập nhật thất bại: {0}", "Update download failed: {0}"),
        ["Upd.NoAsset"] = ("Bản phát hành {0} không có file cài đặt NexoConverter-Setup-*.exe", "Release {0} has no NexoConverter-Setup-*.exe installer"),
        ["Upd.Ready"] = ("Đã tải bản {0} — sẵn sàng cài đặt", "Version {0} downloaded — ready to install"),
        ["Upd.NoPortableAsset"] = ("Bản phát hành {0} không có file NexoConverter-Portable-*.exe", "Release {0} has no NexoConverter-Portable-*.exe"),

        // ---- "!" buttons, clean-up page, list of fixes
        ["Nav.Mmo"] = ("Convert MMOItems", "Convert MMOItems"),
        ["Nav.Mobs"] = ("Convert Mob Pack", "Convert Mob Pack"),
        ["Nav.Clean"] = ("Dọn dẹp & lịch sử", "Clean up & history"),
        ["I.ClickMore"] = ("Bấm để xem giải thích chi tiết", "Click for the full explanation"),
        ["U.PS.Note"] = ("Nén resource pack để người chơi tải nhanh hơn.", "Compresses the resource pack so players download less."),
        ["U.Lob.Note"] = ("Nexo tự đưa pack lên LobFile và gửi link cho người chơi, không cần mở cổng.", "Nexo uploads the pack to LobFile and sends players the link, no open port needed."),
        ["U.TE.Note"] = ("Chữ có hiệu ứng động: cầu vồng, gợn sóng, viền, phát sáng…", "Animated text: rainbow, wave, outline, glow…"),
        ["U.TE.EditNote"] = ("Mỗi dòng là một màu chữ và hiệu ứng của nó.", "One line per text colour and its effects."),
        ["Q.Sounds"] = ("Chuyển đổi âm thanh", "Convert sounds"),
        ["Q.SoundsSub"] = ("sounds.json và file .ogg có trong pack", "sounds.json and .ogg files found in packs"),
        ["C.FixList"] = ("Lỗi sửa được", "What can be fixed"),
        ["C.FixListTitle"] = ("Các lỗi app tự sửa được", "Problems the app fixes by itself"),
        ["C.FixListSub"] = ("\"Tự sửa\": nút Tự sửa tất cả sửa ngay trên thư mục Nexo đã chọn. \"Khi chuyển đổi\": app tự xử lý lúc chuyển pack, chuyển lại là hết lỗi.", "\"Auto-fix\": Auto-fix all repairs it in the chosen Nexo folder. \"While converting\": handled during a conversion, so converting again removes it."),
        ["C.FixWhereAuto"] = ("Tự sửa", "Auto-fix"),
        ["C.FixWhereConvert"] = ("Khi chuyển đổi", "While converting"),
        ["C.ClientNotRun"] = ("Chọn jar server, rồi kiểm một pack.zip hoặc pack.zip trên server", "Choose the server jar, then check a pack.zip or the one on the server"),
        ["Cl.Clean"] = ("Dọn mục đã chọn", "Clean selected"),
        ["Cl.Refresh"] = ("Quét lại", "Scan again"),
        ["Cl.Total"] = ("Có thể dọn tới {0}. Tích mục muốn dọn rồi bấm Dọn mục đã chọn.", "Up to {0} can be cleaned. Tick what to remove, then press Clean selected."),
        ["Cl.Size"] = ("{0} file · {1}", "{0} files · {1}"),
        ["Cl.Entries"] = ("{0} mục", "{0} entries"),
        ["Cl.Empty"] = ("Không có gì để dọn", "Nothing to clean"),
        ["Cl.Done"] = ("Đã dọn xong", "Cleaned"),
        ["Cl.Busy"] = ("App đang chuyển đổi, tải lên hoặc cài đặt. Đợi xong rồi dọn.", "A conversion, upload or install is running. Clean up when it is done."),
        ["Cl.Confirm"] = ("Dọn các mục này?\n\n{0}\n\nFile Nexo đã chuyển đổi được đưa vào Thùng rác. Các mục khác bị xoá hẳn.", "Clean these?\n\n{0}\n\nConverted Nexo files go to the Recycle Bin. Everything else is deleted for good."),
        ["Cl.Temp"] = ("File tạm", "Temporary files"),
        ["Cl.Temp.Sub"] = ("Sót lại khi app bị tắt giữa chừng, cũ hơn 12 giờ", "Left behind when the app was closed mid-run, older than 12 hours"),
        ["Cl.Logs"] = ("Log đã tải", "Downloaded logs"),
        ["Cl.Logs.Sub"] = ("latest.log và pack.zip lấy từ server để kiểm tra", "latest.log and pack.zip fetched from the server for checks"),
        ["Cl.History"] = ("Lịch sử chuyển đổi", "Conversion history"),
        ["Cl.History.Sub"] = ("Danh sách Lịch sử bên dưới, không xoá file nào", "The History list below, no files are deleted"),
        ["Cl.Output"] = ("File Nexo đã chuyển đổi", "Converted Nexo files"),
        ["Cl.Output.Sub"] = ("Chỉ file app tạo mà bạn chưa sửa, đưa vào Thùng rác", "Only files the app made and you did not edit, moved to the Recycle Bin"),
        ["Cl.Backup"] = ("Bản sao settings.yml cũ", "Old settings.yml copies"),
        ["Cl.Backup.Sub"] = ("App lưu lại trước mỗi lần Tiện ích sửa settings.yml", "Saved each time Utilities edited settings.yml"),
        ["Cl.Downloads"] = ("Bản tải của Tiện ích", "Utility downloads"),
        ["Cl.Downloads.Sub"] = ("PackSquash, Text Effects. Cần thì app tải lại", "PackSquash, Text Effects. Downloaded again when needed"),
        ["Cl.Reference"] = ("Server thử và jar Minecraft", "Test server and Minecraft jars"),
        ["Cl.Reference.Sub"] = ("Java, Paper, jar client dùng để đối chiếu và kiểm pack. Cần thì app tải lại", "Java, Paper and client jars used for comparing and checking. Downloaded again when needed"),
        ["I.Quick"] = ("Chọn nguồn, chọn đầu ra, bấm Chuyển đổi.", "Choose a source, choose an output, press Convert."),
        ["I.Quick.More"] = ("Dùng để làm gì\nChuyển pack ItemsAdder, Oraxen hoặc resource pack sang dạng Nexo đọc được.\n\nCách làm\n1. Bấm Chọn nguồn… (thư mục hoặc .zip), hoặc kéo thả vào cửa sổ.\n2. Xem kết quả quét, bỏ tích thứ không cần.\n3. Chọn thư mục Đầu ra. App tạo thư mục Nexo bên trong.\n4. Bấm Chuyển đổi. Xong thì chép thư mục Nexo vào plugins/Nexo trên server rồi chạy /nexo reload all.\n\nVì sao cần\nNexo không đọc thẳng cấu hình của ItemsAdder và Oraxen. Thư mục nguồn không bao giờ bị sửa.", "What it does\nTurns ItemsAdder, Oraxen or resource packs into what Nexo reads.\n\nHow\n1. Press Choose source… (folder or .zip), or drop it on the window.\n2. Look at the scan result and untick what you do not need.\n3. Choose the Output folder. A Nexo folder is created inside it.\n4. Press Convert. Then copy the Nexo folder to plugins/Nexo on the server and run /nexo reload all.\n\nWhy\nNexo cannot read ItemsAdder or Oraxen configs directly. The source folder is never changed."),
        ["I.Scan"] = ("Bỏ tích nhóm hoặc file không muốn chuyển.", "Untick groups or files you do not want."),
        ["I.Scan.More"] = ("Dùng để làm gì\nCho thấy app tìm được gì trong nguồn, chia theo nhóm: item, giáp, nội thất, glyph…\n\nCách làm\nBấm mũi tên để mở nhóm. Bỏ tích cả nhóm hoặc từng file. Sửa file nguồn xong thì bấm Quét lại.\n\nVì sao cần\nChuyển ít thứ hơn thì pack nhẹ hơn và dễ tìm lỗi hơn.", "What it does\nShows what was found in the source, by group: items, armor, furniture, glyphs…\n\nHow\nUse the arrow to open a group. Untick a group or single files. Press Rescan after editing the source.\n\nWhy\nConverting less keeps the pack small and problems easy to find."),
        ["I.Content"] = ("Tắt loại nội dung bạn không muốn chuyển.", "Switch off the kinds of content you do not want."),
        ["I.Content.More"] = ("Dùng để làm gì\nChọn loại nội dung được quét và chuyển: item, giáp, âm thanh, tranh… Loại đang tắt bị ẩn khỏi kết quả quét.\n\nCách làm\nBật hoặc tắt từng dòng. App tự nhớ cho lần sau. Dòng ghi \"Thư mục vừa quét không có\" nghĩa là nguồn không có loại đó.\n\nVì sao cần\nVí dụ server đã có plugin âm thanh riêng thì tắt Âm thanh để không bị trùng.", "What it does\nPicks which kinds of content are scanned and converted: items, armor, sounds, paintings… A switched-off kind is hidden from the scan result.\n\nHow\nTurn rows on or off; the app remembers them. \"Not in the scanned folder\" means the source has none of that kind.\n\nWhy\nFor example, switch Sounds off when another plugin already provides them."),
        ["I.Options"] = ("Để mặc định nếu bạn mới dùng. App tự lưu.", "Leave the defaults if you are new. Saved automatically."),
        ["I.Options.More"] = ("Dùng để làm gì\nQuyết định app sửa lỗi gì và ghi file ra kiểu nào ở mọi lần chuyển đổi.\n\nCách làm\nĐổi tuỳ chọn ở đây, rồi sang Convert Pack bấm Chuyển đổi. Mỗi dòng có nút ! giải thích riêng.\n\nVì sao cần\nMặc định hợp với hầu hết server. Chỉ đổi khi bạn cần kiểu đầu ra khác.", "What it does\nDecides what the app repairs and how files are written, for every conversion.\n\nHow\nChange it here, then press Convert on Convert Pack. Each row has its own ! button.\n\nWhy\nThe defaults suit most servers. Change them only when you need another kind of output."),
        ["I.Fix"] = ("Nên để Bật.", "Keep it on."),
        ["I.Fix.More"] = ("Dùng để làm gì\nConverter có sẵn trong Nexo 1.19.1 bị lỗi ở vài chỗ: mũ, giáp, cung, item vanilla tím đen… Bật thì app xử lý đúng các chỗ đó.\n\nKhi nào tắt\nChỉ khi bạn muốn kết quả giống hệt plugin Nexo, kể cả lỗi.", "What it does\nNexo 1.19.1\u0027s own converter gets some things wrong: hats, armor, bows, purple/black vanilla items… When on, the app handles those correctly.\n\nWhen to turn it off\nOnly if you want exactly what the Nexo plugin writes, bugs included."),
        ["I.Sanitize"] = ("Nên để Bật.", "Keep it on."),
        ["I.Sanitize.More"] = ("Dùng để làm gì\nSửa file model hỏng: parent sai, texture trỏ nhầm, khối rỗng. Nexo bỏ qua các model này nên item hiện ô tím đen.\n\nKhi nào tắt\nChỉ khi bạn muốn giữ nguyên model của tác giả pack. Xem danh sách đầy đủ ở Kiểm tra pack › Lỗi sửa được.", "What it does\nRepairs broken model files: wrong parents, wrong texture paths, empty elements. Nexo skips such models, so the item turns purple/black.\n\nWhen to turn it off\nOnly to keep the pack author\u0027s models untouched. The full list is in Pack checks › What can be fixed."),
        ["I.Pow2"] = ("Nên để Bật nếu item bị mờ.", "Keep it on if items look blurry."),
        ["I.Pow2.More"] = ("Dùng để làm gì\nMinecraft làm mờ ảnh có cạnh không phải 2, 4, 8, 16, 32… Nexo báo \"bad resolution-ratio\". App phóng ảnh lên cỡ hợp lệ gần nhất và giữ nét pixel.\n\nKhông đụng tới\nTexture của model 3D, font và ảnh động.", "What it does\nMinecraft blurs images whose sides are not 2, 4, 8, 16, 32… Nexo reports \"bad resolution-ratio\". The app scales them up to a valid size and keeps the pixels crisp.\n\nLeft alone\nTextures of 3D models, fonts and animated images."),
        ["I.Zip"] = ("Bật khi muốn gửi hoặc tải lên bằng một file.", "Turn on to send or upload a single file."),
        ["I.Zip.More"] = ("Dùng để làm gì\nTạo thêm Nexo.zip bên cạnh thư mục Nexo đầu ra.\n\nCách dùng\nTải Nexo.zip lên thư mục plugins của server bằng panel rồi giải nén tại đó. Nhanh hơn nhiều so với tải hàng nghìn file nhỏ.", "What it does\nAlso writes Nexo.zip next to the output Nexo folder.\n\nHow to use it\nUpload Nexo.zip to the server\u0027s plugins folder in your panel and extract it there. Much faster than uploading thousands of small files."),
        ["I.Mmo"] = ("Đưa item của pack vào MMOItems để đặt chỉ số cho chúng.", "Adds a pack's items to MMOItems so you can give them stats."),
        ["I.Mmo.More"] = ("Cách làm\n1. Chuyển pack ở tab Convert Pack trước: model của item nằm trong pack của Nexo, nên server cần cả hai.\n2. Chọn nguồn: thư mục Nexo vừa chuyển, hoặc pack ItemsAdder, Oraxen.\n3. Bật loại cần chuyển. Mở từng loại để bỏ chọn item hoặc đổi loại cho item.\n4. Chọn nơi thêm rồi bấm Chuyển đổi, sau đó chạy /mmoitems reload.\n\nItem cũ của bạn\nApp chỉ thêm item mới vào cuối file trong MMOItems/item. Item đã có, ở bất kỳ loại nào, được giữ nguyên. Bản cũ của file được sao lưu trước, đường dẫn nằm trong nhật ký.\n\nKhông chuyển\nNội thất, block, đĩa nhạc, tranh (chỉ chạy qua Nexo). Sát thương, giáp và chỉ số khác phải tự đặt trong MMOItems.", "How\n1. Convert the pack on the Convert Pack tab first: the models come from Nexo's pack, so the server needs both.\n2. Choose the source: the Nexo folder you just made, or an ItemsAdder or Oraxen pack.\n3. Turn on the types you want. Open a type to untick items or give an item another type.\n4. Choose where to add them, press Convert, then run /mmoitems reload.\n\nYour own items\nThe app only adds new items at the end of the files in MMOItems/item. Items that are already there, in any type, stay as they are. The old files are backed up first, the path is in the log.\n\nNot converted\nFurniture, blocks, music discs and paintings (they only work through Nexo). Set damage, armor and other stats in MMOItems yourself."),
        ["I.MmoTypes"] = ("Chỉ loại đang bật mới được chuyển. App tự nhớ lựa chọn.", "Only the types that are on are converted. The app remembers them."),
        ["I.MmoTypes.More"] = ("App chọn loại theo tên và vật liệu của item: fire_ring → Ring, blood_dagger → Dagger, cúp và xẻng → Tool, item mặc được → Armor. Không nhận ra thì vào Miscellaneous.\n\nSai loại thì mở loại đó trong kết quả quét và chọn lại ở cuối dòng.", "The type comes from the item's name and material: fire_ring → Ring, blood_dagger → Dagger, pickaxes and shovels → Tool, worn items → Armor. Anything else goes to Miscellaneous.\n\nWrong type? Open it in the scan result and pick another at the end of the row."),
        ["I.Conflict"] = ("Bỏ qua: an toàn nhất. Ghi đè: thay hết. Tự đổi tên: giữ cả hai.", "Skip: safest. Overwrite: replace all. Auto-rename: keep both."),
        ["I.Conflict.More"] = ("Khi đầu ra đã có file cùng tên\n• Bỏ qua: giữ file bạn đã sửa. File do app tạo từ cùng nguồn mà bạn chưa sửa vẫn được cập nhật, nên lỗi của bản app cũ không còn sót lại.\n• Ghi đè: thay mọi file trùng tên, kể cả file bạn đã sửa.\n• Tự đổi tên: file .yml trùng được lưu thành ten_1.yml, ten_2.yml… Texture và model giữ bản cũ.\n\nconverter.yml và sounds.yml luôn được gộp ở chế độ Bỏ qua và Tự đổi tên.", "When the output already has a file with that name\n• Skip: keeps files you edited. Files the app wrote from the same source and you did not edit are still updated, so mistakes of an older version do not stay behind.\n• Overwrite: replaces every file with that name, your edits included.\n• Auto-rename: a conflicting .yml is saved as name_1.yml, name_2.yml… Textures and models keep the old file.\n\nconverter.yml and sounds.yml are always merged in Skip and Auto-rename."),
        ["I.Sounds"] = ("Chọn Dạng Nexo nếu muốn sửa âm thanh trong sounds.yml.", "Pick Nexo to manage sounds in sounds.yml."),
        ["I.Sounds.More"] = ("Dùng để làm gì\n• Dạng ItemsAdder: giữ sounds.json và file .ogg ở chỗ cũ (pack/external_packs/ItemsAdder).\n• Dạng Nexo: ghi danh sách vào sounds.yml, chuyển file .ogg sang pack/assets/<namespace>/sounds.\n\nCách làm\nChọn Dạng Nexo rồi chuyển đổi. File .ogg chưa có tên trong sounds.json cũng được thêm, id lấy theo đường dẫn. Nếu server đã có sounds.yml, trang NixSCP gộp thêm chứ không ghi đè.\n\nVì sao cần\nsounds.yml là chỗ Nexo quản lý âm thanh: đổi âm lượng, thêm đĩa nhạc dễ hơn. Id âm thanh giữ nguyên nên plugin khác vẫn phát được. sounds.json có thiết lập mà sounds.yml không ghi được thì app giữ nguyên và báo trong nhật ký.", "What it does\n• ItemsAdder: sounds.json and .ogg files stay where they are (pack/external_packs/ItemsAdder).\n• Nexo: the list goes to sounds.yml, .ogg files to pack/assets/<namespace>/sounds.\n\nHow\nPick Nexo and convert. .ogg files not named in a sounds.json are added too, with an id made from their path. If the server already has a sounds.yml, the NixSCP page merges into it instead of replacing it.\n\nWhy\nsounds.yml is where Nexo manages sounds: changing volume or adding music discs is easier. Sound ids stay the same, so other plugins still play them. A sounds.json with settings sounds.yml cannot hold is kept and reported in the log."),
        ["I.Plain"] = ("MMOItems/ModelEngine tự quản item: chọn Gói bên thứ ba. Còn lại: Dạng Nexo.", "MMOItems/ModelEngine own the items: pick Third-party pack. Otherwise: Nexo."),
        ["I.Loose"] = ("Bật khi chỉ có file .json và .png rời.", "Turn on when you only have loose .json and .png files."),
        ["I.Utils"] = ("Mỗi thẻ là một công cụ riêng, chỉ dùng thẻ bạn cần.", "Each card is a separate tool, use only what you need."),
        ["I.Utils.More"] = ("Dùng để làm gì\nChỉnh cách chuyển đổi, cài thêm tiện ích cho Nexo và các công cụ kiểm tra.\n\nAn toàn\nMỗi tiện ích chỉ sửa đúng khoá cần thiết trong settings.yml. Bản cũ được lưu trong thư mục dữ liệu app trước khi sửa.\n\nThư mục hay Lên server\nThư mục: ghi vào thư mục Nexo trên máy, bạn tự tải lên. Lên server: ghi thẳng qua NixSCP, cần chọn site ở trang NixSCP trước.", "What it does\nConversion options, extras for Nexo and checking tools.\n\nSafe\nEach tool edits only the keys it needs in settings.yml. The old file is saved in the app data folder first.\n\nFolder or Server\nFolder: writes to a Nexo folder on this PC, you upload it. Server: writes directly through NixSCP; choose a site on the NixSCP page first."),
        ["I.PackSquash"] = ("Chọn hệ điều hành của server (thường Linux x64) rồi bấm Cài & bật.", "Pick the server\u0027s OS (usually Linux x64), then Install & enable."),
        ["I.LobFile"] = ("Dán API key từ lobfile.com rồi bấm Áp dụng.", "Paste the API key from lobfile.com, then Apply."),
        ["I.LobFile.More"] = ("Cách làm\n1. Tạo tài khoản ở lobfile.com và lấy API key.\n2. Chọn Thư mục hoặc Lên server, dán key, bấm Áp dụng.\n3. Khởi động lại server.", "How\n1. Create an account on lobfile.com and get an API key.\n2. Pick Folder or Server, paste the key, press Apply.\n3. Restart the server."),
        ["I.TextEffects"] = ("Bấm Tải & cài, restart server, rồi dùng đúng mã màu.", "Download & install, restart the server, then use the exact colour codes."),
        ["I.Mobs"] = ("Thả pack vào, chọn pack cần cài, bấm Cài pack mob.", "Drop a pack, tick what you want, press Install."),
        ["I.TeEdit"] = ("Sửa dòng cần đổi rồi bấm Tải & cài.", "Edit the line, then press Download & install."),
        ["I.Jar"] = ("Chỉ cần khi Nexo ra bản mới: chọn file nexo-x.y.z.jar.", "Only needed for a new Nexo version: choose nexo-x.y.z.jar."),
        ["I.Data"] = ("Mở thư mục để sao lưu cài đặt.", "Open the folder to back up your settings."),
        ["I.Data.More"] = ("Dùng để làm gì\nNơi app lưu cài đặt và lịch sử (settings.json).\n\nCách làm\nMuốn chuyển sang máy khác thì chép thư mục này theo. Muốn xoá bớt thì dùng trang Dọn dẹp & lịch sử.", "What it does\nWhere the app keeps settings and history (settings.json).\n\nHow\nCopy this folder to move to another PC. To remove things, use the Clean up & history page."),
        ["I.Check"] = ("Chọn thư mục Nexo, bấm Kiểm tra, rồi Tự sửa tất cả.", "Choose the Nexo folder, press Check, then Auto-fix all."),
        ["I.Client"] = ("Chọn jar server một lần, rồi bấm Kiểm pack.zip trên server.", "Choose the server jar once, then Check pack.zip on the server."),
        ["I.Log"] = ("Chạy /nexo reload all, rồi bấm Lấy log từ server.", "Run /nexo reload all, then Fetch server log."),
        ["I.Log.More"] = ("Ba nhóm kết quả\n• Do app tạo: chuyển đổi lại hoặc bấm Tự sửa.\n• File cũ cần xoá: xoá trên panel, vì SFTP không xoá được.\n• Bỏ qua: của pack khác hoặc lỗi riêng của Nexo.", "Three groups\n• Made by the app: convert again or use Auto-fix.\n• Old files to delete: delete them on the panel, SFTP cannot.\n• Ignored: other packs or Nexo\u0027s own issues."),
        ["I.Push"] = ("Chọn site, bấm Tải lên, rồi chạy /nexo reload all trong game.", "Pick a site, press Upload, then run /nexo reload all in game."),
        ["I.Push.More"] = ("Dùng để làm gì\nTải thư mục Nexo lên server mà không cần mở panel.\n\nCách làm\n1. Mở NixSCP và bật Agent Access.\n2. Chọn nixscp.exe, tải danh sách site, chọn site.\n3. Kiểm tra Thư mục trên server (thường là /plugins/Nexo).\n4. Bấm Tải lên. File lỗi thì bấm Thử lại file lỗi.\n5. Vào game chạy /nexo reload all.\n\nVì sao dùng NixSCP\nMật khẩu luôn nằm trong NixSCP. App không đọc cấu hình và không hỏi mật khẩu.", "What it does\nUploads the Nexo folder without opening the panel.\n\nHow\n1. Open NixSCP and turn on Agent Access.\n2. Choose nixscp.exe, load the sites, pick one.\n3. Check the Remote folder (usually /plugins/Nexo).\n4. Press Upload. Use Retry failed if some files fail.\n5. Run /nexo reload all in game.\n\nWhy NixSCP\nPasswords stay inside NixSCP. The app never reads its configuration or asks for them."),
        ["I.Merge"] = ("Nên để Bật.", "Keep it on."),
        ["I.Merge.More"] = ("Dùng để làm gì\nTải converter.yml và sounds.yml trên server về, thêm phần còn thiếu rồi mới tải lên.\n\nVì sao cần\nconverter.yml ghi item cũ đổi sang id nào. Ghi đè thì item người chơi đang có không đổi được sang id mới. sounds.yml chứa cả âm thanh bạn tự thêm.", "What it does\nDownloads converter.yml and sounds.yml from the server, adds what is missing, then uploads them.\n\nWhy\nconverter.yml records which id old items change to. Overwriting it leaves items players already own on their old id. sounds.yml also holds sounds you added yourself."),
        ["I.History"] = ("Bấm Quét lại nguồn để chạy lại một lần cũ.", "Press Rescan input to repeat an old run."),
        ["I.History.More"] = ("Dùng để làm gì\nLưu mỗi lần chuyển đổi: nguồn, đầu ra, số file, cảnh báo, lỗi.\n\nCách làm\nMở đầu ra để xem kết quả, Quét lại nguồn để chạy lại, biểu tượng thùng rác để bỏ một dòng. Xoá lịch sử không xoá file đã chuyển.", "What it does\nKeeps every conversion: source, output, file count, warnings, errors.\n\nHow\nOpen output shows the result, Rescan input runs it again, the bin removes one line. Clearing history does not delete converted files."),
        ["I.Clean"] = ("Tích mục cần dọn rồi bấm Dọn mục đã chọn.", "Tick what to remove, then press Clean selected."),
        ["I.Clean.More"] = ("Dùng để làm gì\nLấy lại dung lượng: file tạm, log, bản sao cũ, file Nexo đã chuyển đổi, lịch sử.\n\nAn toàn\n• App hỏi lại trước khi dọn.\n• File Nexo đã chuyển đổi vào Thùng rác, có thể khôi phục. File bạn đã sửa hoặc tự thêm được giữ lại.\n• Các mục khác bị xoá hẳn, nhưng app tạo hoặc tải lại được. Riêng lịch sử và bản sao settings.yml cũ thì không lấy lại được.\n• Không đụng tới thư mục nguồn và file trên server.", "What it does\nFrees disk space: temporary files, logs, old copies, converted Nexo files, history.\n\nSafe\n• The app asks before cleaning.\n• Converted Nexo files go to the Recycle Bin and can be restored. Files you edited or added stay.\n• Everything else is deleted for good, but can be made or downloaded again. History and old settings.yml copies cannot.\n• Source folders and files on the server are never touched."),
        ["I.Appearance"] = ("Chữ nhỏ quá thì tăng Kích cỡ giao diện.", "Raise Interface size if text is too small."),
        ["I.Appearance.More"] = ("Đổi ngôn ngữ, giao diện sáng hoặc tối, và cỡ chữ. Có hiệu lực ngay, không cần mở lại app.\n\nPhím tắt cỡ chữ: Ctrl + = để tăng, Ctrl + - để giảm, Ctrl + 0 về 100%.", "Language, light or dark theme, and text size. Applied at once, no restart.\n\nSize shortcuts: Ctrl + = larger, Ctrl + - smaller, Ctrl + 0 back to 100%."),
        ["I.Updates"] = ("Bấm Kiểm tra cập nhật để xem có bản mới không.", "Press Check for updates to look for a new version."),
        ["I.Updates.More"] = ("Dùng để làm gì\nTải bản mới từ trang GitHub của app. Bản mới sửa lỗi chuyển đổi và theo kịp phiên bản Nexo.\n\nSau khi cập nhật\nChuyển đổi lại vào đúng thư mục đầu ra cũ: app tự cập nhật các file nó đã tạo mà bạn chưa sửa.", "What it does\nDownloads new versions from the app\u0027s GitHub page. They fix conversion problems and keep up with Nexo.\n\nAfter an update\nConvert into the same output folder again: files the app made and you did not edit are updated."),
        ["I.License"] = ("App miễn phí, mã nguồn mở theo giấy phép MIT.", "Free and open source under the MIT license."),
        ["I.License.More"] = ("Bạn được dùng, sửa và chia sẻ app, kể cả cho server thu phí, miễn là giữ thông báo bản quyền.\n\nThành phần bên thứ ba: danh sách thư viện và hình ảnh của người khác mà app dùng. Giấy phép này không áp dụng cho pack bạn chuyển đổi: pack vẫn thuộc về tác giả của nó.", "You may use, change and share the app, also for paid servers, as long as the copyright notice stays.\n\nThird-party notices list the libraries and images the app uses. This license does not cover the packs you convert: they still belong to their authors."),

        // ---- licenses
        ["Lic.Section"] = ("Giấy phép & bên thứ ba", "License & third-party notices"),
        ["Lic.Text"] = ("Nexo Converter được phát hành theo giấy phép MIT.", "Nexo Converter is released under the MIT license."),
        ["Lic.License"] = ("Giấy phép sử dụng", "License"),
        ["Lic.Notices"] = ("Thành phần bên thứ ba", "Third-party notices"),
        ["Common.Close"] = ("Đóng", "Close"),
        ["Err.NotFound"] = ("Không tìm thấy: {0}", "Not found: {0}"),
    };
}

/// <summary>{s:T Key} → live binding to Loc.I[Key].</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public string Key { get; set; } = "";
    public TExtension() { }
    public TExtension(string key) => Key = key;

    public override object ProvideValue(IServiceProvider sp)
    {
        var b = new Binding($"[{Key}]") { Source = Loc.I, Mode = BindingMode.OneWay };
        return b.ProvideValue(sp);
    }
}
