using System.Text;
using PortalNfseLocal;

var tests = new (string Name, Action Run)[]
{
    ("Calcula o mês fechado anterior através da virada de ano", PreviousMonth),
    ("Normaliza e valida CNPJ", CnpjValidation),
    ("Lê XML NFS-e do padrão nacional", ReadsNfseXml),
    ("Filtra emitente e intervalo inclusivo", FiltersIssuerAndDates),
    ("Rejeita XML malformado e sem data de emissão", RejectsInvalidXml),
};

var failures = new List<string>();
foreach (var test in tests)
{
    try { test.Run(); Console.WriteLine($"PASS {test.Name}"); }
    catch (Exception exception) { failures.Add($"FAIL {test.Name}: {exception.Message}"); }
}

if (failures.Count > 0)
{
    Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
    Environment.ExitCode = 1;
}

static void PreviousMonth()
{
    var period = NfseRules.PreviousCompleteMonth(new DateOnly(2026, 1, 1));
    Equal(new DateOnly(2025, 12, 1), period.Start);
    Equal(new DateOnly(2025, 12, 31), period.End);
}

static void CnpjValidation()
{
    Equal("04252011000110", NfseRules.NormalizeCnpj("04.252.011/0001-10"));
    Throws<ArgumentException>(() => NfseRules.NormalizeCnpj("04.252.011/0001-11"));
}

static void ReadsNfseXml()
{
    var xml = Xml("04252011000110", "2026-11-30T16:32:58-03:00");
    True(NfseRules.TryReadIssuedNfse(Encoding.UTF8.GetBytes(xml), out var document));
    Equal("04252011000110", document.EmitterCnpj);
    Equal(new DateOnly(2026, 11, 30), document.IssueDate);
}

static void FiltersIssuerAndDates()
{
    var document = Read(Xml("04252011000110", "2026-11-30T16:32:58-03:00"));
    var period = new DateRange(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
    True(NfseRules.IsIssuedByInPeriod(document, "04.252.011/0001-10", period));
    False(NfseRules.IsIssuedByInPeriod(document, "11.222.333/0001-81", period));
    False(NfseRules.IsIssuedByInPeriod(document, "04.252.011/0001-10", new DateRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31))));
}

static void RejectsInvalidXml()
{
    False(NfseRules.TryReadIssuedNfse(Encoding.UTF8.GetBytes("<NFSe>"), out _));
    False(NfseRules.TryReadIssuedNfse(Encoding.UTF8.GetBytes(Xml("04252011000110", null)), out _));
}

static NfseDocument Read(string xml)
{
    if (!NfseRules.TryReadIssuedNfse(Encoding.UTF8.GetBytes(xml), out var document)) throw new Exception("XML de teste deveria ser válido.");
    return document;
}

static string Xml(string cnpj, string? issueDate) => $"""
    <?xml version="1.0" encoding="utf-8"?>
    <NFSe versao="1.01" xmlns="http://www.sped.fazenda.gov.br/nfse">
      <infNFSe Id="NFS000"><emit><CNPJ>{cnpj}</CNPJ></emit>
        <DPS><infDPS>{(issueDate is null ? "" : $"<dhEmi>{issueDate}</dhEmi>")}</infDPS></DPS>
      </infNFSe>
    </NFSe>
    """;

static void True(bool condition) { if (!condition) throw new Exception("Esperava verdadeiro."); }
static void False(bool condition) { if (condition) throw new Exception("Esperava falso."); }
static void Equal<T>(T expected, T actual) where T : notnull { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Esperado {expected}; obtido {actual}."); }
static void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception($"Esperava {typeof(T).Name}."); }
