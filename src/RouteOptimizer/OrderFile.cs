using System.Globalization;
using System.IO.Compression;
using System.Text;
using ExcelDataReader;

namespace DeliveryPlanning;

public record FileTable(string[] Headers, List<string[]> Rows, int[] Mapping);
public record DeliveryInput(string Name, string Phone, string Address, string Weight, string Volume,
    string Start, string End, string Minutes, double? Latitude = null, double? Longitude = null);
public record DeliveryValues(double Weight, double Volume, TimeOnly Start, TimeOnly End, int Minutes);

public sealed partial class OrderImporter
{
    public static readonly string[] Fields = ["CustomerName","CustomerPhone","DeliveryAddress","WeightKg",
        "VolumeM3","TimeWindowStart","TimeWindowEnd","ServiceDurationMin"];
    private static readonly string[][] Aliases = [
        ["імя","імяодержувача","одержувач","піб","name","customer"],
        ["телефон","телефонодержувача","номер телефону","phone"],
        ["адреса","адресадоставки","address"],
        ["маса","вага","масакг","вагакг","weight"],
        ["обєм","обємм³","обємм3","volume"],
        ["від","початок","з","start","зчасу"],
        ["до","кінець","end"],
        ["хвилини","обслуговування","обслуговуванняхв","розвантаженняхв","minutes"]
    ];

    private static string Clean(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    private static string Cell(object? value) => value switch {
        DateTime time => time.ToString("HH:mm", CultureInfo.InvariantCulture),
        TimeSpan span => span.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? ""
    };

    public static FileTable ReadTable(Stream source, string extension)
    {
        if (extension is not (".csv" or ".xlsx")) throw new NotSupportedException("Потрібен CSV або XLSX.");
        if (extension==".xlsx")
        {
            using var zip = new ZipArchive(source,ZipArchiveMode.Read,true);
            if (zip.Entries.Sum(e=>e.Length)>32*1024*1024) throw new InvalidDataException("Завелика книга.");
            source.Position=0;
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var config = new ExcelReaderConfiguration {
            FallbackEncoding=new UTF8Encoding(false,true), AutodetectSeparators=[';',',','\t'], LeaveOpen=true
        };
        using var reader = extension==".xlsx" ? ExcelReaderFactory.CreateOpenXmlReader(source,config)
            : ExcelReaderFactory.CreateCsvReader(source,config);
        if (!reader.Read() || reader.FieldCount is <2 or >128)
            throw new InvalidDataException("Перевірте заголовки та роздільники.");
        string[] Row() => Enumerable.Range(0,reader.FieldCount).Select(i=>Cell(reader.GetValue(i))).ToArray();
        var headers=Row();
        var mapping=Fields.Select((field,i)=>Array.FindIndex(headers,h=>
            Clean(h)==Clean(field) || Aliases[i].Any(alias=>Clean(alias)==Clean(h)))).ToArray();
        var rows=new List<string[]>();
        while (reader.Read())
        {
            if (rows.Count>=2000) throw new InvalidDataException("Розділіть файл на частини до 2000 рядків.");
            rows.Add(Row());
        }
        if (rows.Count==0) throw new InvalidDataException("У файлі немає замовлень.");
        return new(headers,rows,mapping);
    }

    private static bool Amount(string? s,out double number) =>
        double.TryParse(s?.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,out number) && double.IsFinite(number) && number>=0;

    public static string? Validate(DeliveryInput row,out DeliveryValues values)
    {
        values=null!;
        if (string.IsNullOrWhiteSpace(row.Name) || row.Name.Length>120) return "Перевірте ім’я одержувача.";
        if (row.Phone is not {Length: <=32} || !row.Phone.Any(char.IsDigit) ||
            row.Phone.Any(c=>!char.IsDigit(c) && !"+- ()".Contains(c))) return "Перевірте телефон.";
        if (string.IsNullOrWhiteSpace(row.Address) || row.Address.Length>250) return "Вкажіть адресу доставки.";
        if (!Amount(row.Weight,out var kg) || !Amount(row.Volume,out var volume)) return "Перевірте масу та об’єм.";
        if (!TimeOnly.TryParseExact(row.Start,["H:mm","HH:mm","HH:mm:ss"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var a) ||
            !TimeOnly.TryParseExact(row.End,["H:mm","HH:mm","HH:mm:ss"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var b) ||
            a>=b) return "Перевірте початок і кінець часового вікна.";
        if (!int.TryParse(row.Minutes,out var duration) || duration<0) return "Вкажіть цілу кількість хвилин.";
        values=new(kg,volume,a,b,duration);
        return null;
    }
}
