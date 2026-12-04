using System.IO.Compression;
using System.ComponentModel;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using NfsePainel;
using PortalNfseLocal;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var sampleXml = """
    <?xml version="1.0" encoding="utf-8"?>
    <NFSe xmlns="http://www.sped.fazenda.gov.br/nfse" versao="1.01">
      <infNFSe Id="NFS11111111111111111111111111111111111111111111111111">
        <dhProc>2026-11-30T16:32:58-03:00</dhProc>
        <emit><CNPJ>04252011000110</CNPJ></emit>
      </infNFSe>
    </NFSe>
    """;
byte[] compressed;
using (var output = new MemoryStream())
{
    using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        gzip.Write(Encoding.UTF8.GetBytes(sampleXml));
    compressed = output.ToArray();
}

var payload = JsonSerializer.Serialize(new
{
    StatusProcessamento = "DOCUMENTOS_LOCALIZADOS",
    TipoConsulta = "Procuracao",
    UltNSU = "51",
    MaxNSU = "51",
    LoteDFe = new[]
    {
        new { NSU = "51", TipoDocumento = "NFSE", ChaveAcesso = "11111111111111111111111111111111111111111111111111", ArquivoXml = Convert.ToBase64String(compressed) }
    },
    Erros = Array.Empty<object>(),
    Alertas = Array.Empty<object>()
});

var page = AdnResponseParser.Parse(payload);
Assert(page.LastNsu == 51, "cursor NSU deve ser lido");
Assert(page.MaxNsu == 51, "NSU máximo deve ser lido");
Assert(page.QueryType == "Procuracao", "tipo de autorização deve ser informado");
Assert(page.Documents.Count == 1, "um DF-e deve ser extraído");
Assert(page.Documents[0].Xml.SequenceEqual(Encoding.UTF8.GetBytes(sampleXml)), "XML gzip/base64 deve ser recuperado sem alteração");

Assert(AdnClient.ExtractErrorCode("{\"erros\":[{\"codigo\":\"E2245\",\"descricao\":\"sem autorização\"}]}") == "E2245",
    "código de erro da API deve ser lido sem depender de maiúsculas/minúsculas");
var tlsMessage = AdnClient.DescribeTransportFailure(new HttpRequestException("detalhe interno", new AuthenticationException("detalhe sensível de TLS")));
Assert(tlsMessage.Contains("TLS", StringComparison.OrdinalIgnoreCase) && !tlsMessage.Contains("detalhe sensível", StringComparison.OrdinalIgnoreCase),
    "falha TLS deve ter orientação sem exibir detalhes internos");
var transportDetail = AdnClient.GetSafeTransportDetail(new HttpRequestException("detalhe interno", new AuthenticationException("texto privado")));
Assert(transportDetail.Contains("AuthenticationException", StringComparison.Ordinal) && !transportDetail.Contains("texto privado", StringComparison.Ordinal),
    "detalhe TLS do log deve registrar tipos/códigos sem mensagem privada");
var unknownCredential = new HttpRequestException("detalhe interno",
    new AuthenticationException("TLS", new Win32Exception(-2146893043)));
Assert(AdnClient.GetTransportCategory(unknownCredential) == "unknown-credentials",
    "SEC_E_UNKNOWN_CREDENTIALS deve ser separado de falha TLS genérica");

using (var rsa = RSA.Create(2048))
{
    var request = new CertificateRequest("CN=Fixture A1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var usages = new OidCollection { new("1.3.6.1.5.5.7.3.2") };
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, critical: false));
    using var fixtureCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    var pfx = fixtureCertificate.Export(X509ContentType.Pfx, "fixture-password");
    using var client = new AdnClient(pfx, "fixture-password", "04252011000110", AdnEnvironment.Production);
    Assert(client.HasClientAuthentication && client.CertificateCount == 1, "A1 com uso Client Authentication deve ser aceito no preflight local");
    CryptographicOperations.ZeroMemory(pfx);
}

var badPayload = "{\"StatusProcessamento\":\"DOCUMENTOS_LOCALIZADOS\",\"LoteDFe\":[{\"NSU\":\"51\",\"ArquivoXml\":\"nao-e-gzip\"}]}";
var rejected = false;
try { _ = AdnResponseParser.Parse(badPayload); }
catch (InvalidDataException) { rejected = true; }
Assert(rejected, "payload inválido deve falhar sem ser tratado como XML");

var emptyPage = AdnResponseParser.Parse("{\"StatusProcessamento\":\"NENHUM_DOCUMENTO_LOCALIZADO\",\"UltNSU\":\"51\",\"MaxNSU\":\"51\"}");
Assert(emptyPage.Documents.Count == 0 && emptyPage.LastNsu == 51, "fila vazia documentada deve encerrar sem documentos");

var cnpj = "04252011000110";
var key = new string('1', 50);
var storeRoot = Path.Combine(Path.GetTempPath(), "nfse-store-test-" + Guid.NewGuid().ToString("N"));
try
{
    var diagnosticLog = new LocalDiagnosticLog(storeRoot, Guid.NewGuid(), AdnEnvironment.Production);
    diagnosticLog.Write("scan.failed", nsu: 0, httpStatus: 403, apiCode: "E2245", errorType: "AdnApiException", category: "api");
    var logText = File.ReadAllText(Path.Combine(LocalDiagnosticLog.GetLogDirectory(storeRoot), $"scan-{DateTime.Now:yyyy-MM-dd}.jsonl"));
    Assert(logText.Contains("E2245", StringComparison.Ordinal) && logText.Contains("403", StringComparison.Ordinal), "log local deve registrar código e status HTTP");
    Assert(!logText.Contains(cnpj, StringComparison.Ordinal) && !logText.Contains("senha", StringComparison.OrdinalIgnoreCase), "log local não deve incluir CNPJ ou senha");

    var xml = Encoding.UTF8.GetBytes($"""
        <NFSe xmlns="http://www.sped.fazenda.gov.br/nfse" versao="1.01"><infNFSe Id="NFS{key}"><emit><CNPJ>{cnpj}</CNPJ></emit><DPS><infDPS><dhEmi>2026-11-30T16:32:58-03:00</dhEmi></infDPS></DPS></infNFSe></NFSe>
        """);
    var store = new DownloadStore(storeRoot);
    var cached = store.CacheIssued(xml, cnpj, AdnEnvironment.Production);
    Assert(cached?.IsNew == true, "NFS-e emitida válida deve entrar no cache");
    Assert(File.ReadAllBytes(cached!.Document.Path).SequenceEqual(xml), "XML original descompactado deve ser preservado no cache");
    var november = new DateRange(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
    var exported = store.ExportCached(cnpj, AdnEnvironment.Production, november);
    Assert(exported.Count == 1, "documento do último dia deve ser exportado no período inclusivo");
    Assert(store.List(cnpj, AdnEnvironment.Production, november).Count == 1, "documento do período deve aparecer na lista exportada");
    Assert(store.CacheIssued(xml, cnpj, AdnEnvironment.Production)?.IsNew == false, "repetição idêntica não deve contar como novo XML");
    Assert(store.CacheIssued(xml, "11222333000181", AdnEnvironment.Production) is null, "documento de outro emitente deve ser ignorado");
    Assert(store.CacheIssued(xml, cnpj, AdnEnvironment.Restricted)?.IsNew == true, "cache da produção restrita deve ser separado");
    Assert(store.ExportCached(cnpj, AdnEnvironment.Restricted, november).Count == 1, "documento de teste deve ser exportado apenas na pasta de produção restrita");
    Assert(store.List(cnpj, AdnEnvironment.Production, november).Single().Path != store.List(cnpj, AdnEnvironment.Restricted, november).Single().Path, "arquivos de produção e teste devem ficar separados");
    var december = new DateRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
    Assert(store.ExportCached(cnpj, AdnEnvironment.Production, december).Count == 0, "documento fora do período não deve ser exportado");
    Assert(store.List(cnpj, AdnEnvironment.Production, december).Count == 0, "documento de novembro não deve aparecer em dezembro");

    var cursor = new NsuCursorStore(storeRoot);
    cursor.Write(cnpj, AdnEnvironment.Production, 51);
    Assert(cursor.Read(cnpj, AdnEnvironment.Production) == 51, "cursor salvo deve ser retomado");
}
finally
{
    if (Directory.Exists(storeRoot)) Directory.Delete(storeRoot, recursive: true);
}

Console.WriteLine("AdnResponseTests: 25 verificações passaram.");
