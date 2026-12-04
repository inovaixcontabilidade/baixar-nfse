using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace PortalNfseLocal;

public readonly record struct DateRange
{
    public DateRange(DateOnly start, DateOnly end)
    {
        if (end < start) throw new ArgumentException("A data final deve ser igual ou posterior à data inicial.");
        Start = start;
        End = end;
    }

    public DateOnly Start { get; }
    public DateOnly End { get; }

    public bool Contains(DateOnly value) => value >= Start && value <= End;
}

public readonly record struct NfseDocument(string EmitterCnpj, DateOnly IssueDate);

public static class NfseRules
{
    private static readonly XNamespace NfseNamespace = "http://www.sped.fazenda.gov.br/nfse";

    public static DateRange PreviousCompleteMonth(DateOnly today)
    {
        var firstOfCurrentMonth = new DateOnly(today.Year, today.Month, 1);
        var end = firstOfCurrentMonth.AddDays(-1);
        return new DateRange(new DateOnly(end.Year, end.Month, 1), end);
    }

    public static string NormalizeCnpj(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        var digits = new string(value.Where(char.IsDigit).ToArray());
        if (digits.Length != 14 || digits.Distinct().Count() == 1 || !HasValidCheckDigits(digits))
            throw new ArgumentException("Informe um CNPJ válido com 14 dígitos.", nameof(value));
        return digits;
    }

    public static bool TryReadIssuedNfse(ReadOnlySpan<byte> xmlBytes, out NfseDocument document)
    {
        document = default;
        try
        {
            using var stream = new MemoryStream(xmlBytes.ToArray(), writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            var xml = XDocument.Load(reader, LoadOptions.None);
            if (xml.Root?.Name != NfseNamespace + "NFSe") return false;

            var info = xml.Root.Element(NfseNamespace + "infNFSe");
            var cnpj = info?.Element(NfseNamespace + "emit")?.Element(NfseNamespace + "CNPJ")?.Value;
            var issuedAt = info?.Descendants(NfseNamespace + "dhEmi").FirstOrDefault()?.Value;
            if (string.IsNullOrWhiteSpace(cnpj) || string.IsNullOrWhiteSpace(issuedAt)) return false;

            var normalizedCnpj = NormalizeCnpj(cnpj);
            if (!DateTimeOffset.TryParse(issuedAt, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var timestamp)) return false;
            document = new NfseDocument(normalizedCnpj, DateOnly.FromDateTime(timestamp.Date));
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or XmlException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    public static bool IsIssuedByInPeriod(NfseDocument document, string emitterCnpj, DateRange range) =>
        document.EmitterCnpj == NormalizeCnpj(emitterCnpj) && range.Contains(document.IssueDate);

    private static bool HasValidCheckDigits(string cnpj)
    {
        static int Calculate(string digits, int[] weights)
        {
            var sum = weights.Select((weight, index) => (digits[index] - '0') * weight).Sum();
            var remainder = sum % 11;
            return remainder < 2 ? 0 : 11 - remainder;
        }

        var first = Calculate(cnpj, new[] { 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 });
        var second = Calculate(cnpj, new[] { 6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 });
        return cnpj[12] - '0' == first && cnpj[13] - '0' == second;
    }
}
