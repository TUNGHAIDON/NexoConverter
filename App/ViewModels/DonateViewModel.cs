using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using QRCoder;

namespace NexoConverter.App.ViewModels;
public sealed class DonateOption : ObservableObject
{
    private readonly DonateViewModel _owner;
    public DonateOption(DonateViewModel owner, string key, string icon, long amount, string content)
    {
        _owner = owner; Key = key; Icon = icon; Amount = amount; Content = content;
    }
    public string Key { get; }
    /// <summary>Emoji glyph (rendered monochrome by WPF and tinted with the accent colour).</summary>
    public string Icon { get; }
    public long Amount { get; }
    /// <summary>Transfer note, ASCII without diacritics (bank apps strip them anyway).</summary>
    public string Content { get; }
    public string Label => Loc.T("Don." + Key);
    public string AmountText => Amount.ToString("#,0", CultureInfo.GetCultureInfo("vi-VN")) + "đ";

    private bool _selected;
    public bool IsSelected
    {
        get => _selected;
        set { if (Set(ref _selected, value) && value) _owner.Selected = this; }
    }
    internal void RaiseLabel() => OnPropertyChanged(nameof(Label));
}

public sealed class DonateViewModel : ObservableObject
{
    public const string BankName = "VietinBank";
    public const string BankBin = "970415";
    public const string AccountNumber = "107886655584";
    public const string AccountHolder = "NGUYEN PHAM SON TUNG";

    public List<DonateOption> Options { get; }

    public DonateViewModel()
    {
        Options = new()
        {
            new(this, "Noodle", "\U0001F35C", 10_000, "Tang ban goi my tom"),
            new(this, "Coffee", "☕", 50_000, "Tang ban ly ca phe"),
            new(this, "Pho", "\U0001F372", 100_000, "Tang ban bat pho"),
            new(this, "Buffet", "\U0001F37D", 500_000, "Tang ban bua buffet"),
        };
        CopyAccountCommand = new RelayCommand(() => Copy(AccountNumber));
        CopyContentCommand = new RelayCommand(() => Copy(Selected?.Content ?? ""));
        Options[1].IsSelected = true;
        Loc.LanguageChanged += () => Options.ForEach(o => o.RaiseLabel());
    }

    public string Bank => BankName;
    public string Account => AccountNumber;
    public string Holder => AccountHolder;

    private DonateOption? _selected;
    public DonateOption? Selected
    {
        get => _selected;
        set
        {
            if (value == null || !Set(ref _selected, value)) return;
            foreach (var o in Options) if (o != value) o.IsSelected = false;
            OnPropertyChanged(nameof(Content));
            Payload = VietQr.Build(BankBin, AccountNumber, value.Amount, value.Content);
            QrImage = RenderQr(Payload);
        }
    }

    public string Content => Selected?.Content ?? "";

    private string _payload = "";
    public string Payload { get => _payload; private set => Set(ref _payload, value); }

    private BitmapSource? _qr;
    public BitmapSource? QrImage { get => _qr; private set { if (Set(ref _qr, value)) OnPropertyChanged(nameof(QrSize)); } }
    /// <summary>Display size in DIPs = bitmap pixels (1 px per DIP at 100 %), independent of the PNG's DPI tag.</summary>
    public double QrSize => _qr?.PixelWidth ?? 228;

    public ICommand CopyAccountCommand { get; }
    public ICommand CopyContentCommand { get; }

    private static void Copy(string text)
    {
        try { Clipboard.SetText(text); AppServices.Notify(Loc.F("Common.Copied", text)); }
        catch (Exception e) { AppServices.ReportError(e); }
    }

    /// <summary>
    /// QR (ECC M, fixed version 8 so every amount gives the same 49 modules) as a black-on-white PNG with a 4-module
    /// quiet zone, 4 px per module (228 px); shown at its pixel size with nearest-neighbour scaling.
    /// </summary>
    public static BitmapSource RenderQr(string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M, requestedVersion: payload.Length <= 152 ? 8 : -1);
        var png = new PngByteQRCode(data).GetGraphic(4, new byte[] { 0, 0, 0 }, new byte[] { 255, 255, 255 }, true);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }
}
