using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using PortalNfseLocal;

namespace NfsePainel;

public enum AdnEnvironment { Production, Restricted }

public sealed class AdnApiException(string message, string? code = null, int? httpStatus = null) : Exception(message)
{
    public string? Code { get; } = code;
    public int? HttpStatus { get; } = httpStatus;
}

public sealed class AdnClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly X509Certificate2 _certificate;
    private readonly X509Certificate2Collection _certificates;
    private readonly string _privateKeySource;
    private readonly bool _privateKeyUsable;
    private readonly string _baseUrl;
    private readonly string _cnpj;

    public AdnClient(byte[] pfxBytes, string password, string cnpj, AdnEnvironment environment)
    {
        _cnpj = NfseRules.NormalizeCnpj(cnpj);
        if (pfxBytes.Length == 0) throw new ArgumentException("Selecione o arquivo A1 (.pfx/.p12).", nameof(pfxBytes));
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Informe a senha do certificado A1.", nameof(password));

        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.Import(pfxBytes, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException)
        {
            throw new AdnApiException("Não foi possível abrir o A1. Confira o arquivo e a senha informada.");
        }

        var certificate = certificates.Cast<X509Certificate2>().FirstOrDefault(item => item.HasPrivateKey);
        if (certificate is null)
        {
            foreach (var item in certificates) item.Dispose();
            throw new AdnApiException("O certificado selecionado não contém a chave privada necessária para autenticação.");
        }

        var installedCertificate = FindInstalledCertificate(certificate);
        if (installedCertificate is not null)
        {
            var selected = new X509Certificate2Collection { installedCertificate };
            foreach (var item in certificates)
            {
                if (item.Thumbprint.Equals(certificate.Thumbprint, StringComparison.OrdinalIgnoreCase)) item.Dispose();
                else selected.Add(item);
            }
            certificates = selected;
            certificate = installedCertificate;
            _privateKeySource = "existing-windows-store";
        }
        else
        {
            _privateKeySource = "ephemeral-pfx";
        }

        _certificate = certificate;
        _certificates = certificates;
        _privateKeyUsable = CanSignWithPrivateKey(_certificate);
        if (!_privateKeyUsable)
        {
            foreach (var item in _certificates) item.Dispose();
            throw new AdnApiException("O Windows não conseguiu usar a chave privada do A1. Confira a instalação e o acesso ao certificado no repositório pessoal do Windows.");
        }

        if (!HasClientAuthenticationUsage(_certificate))
        {
            foreach (var item in _certificates) item.Dispose();
            throw new AdnApiException("Este A1 não declara uso de autenticação de cliente, exigido para conectar à API. Solicite à certificadora um A1 ICP-Brasil adequado para acesso por API.");
        }

        _baseUrl = environment == AdnEnvironment.Production
            ? "https://adn.nfse.gov.br/contribuintes"
            : "https://adn.producaorestrita.nfse.gov.br/contribuintes";

        var handler = new HttpClientHandler
        {
            ClientCertificateOptions = ClientCertificateOption.Manual,
            CheckCertificateRevocationList = true,
        };
        // Keep the A1 and any intermediate certificates supplied in the PFX available to the TLS chain builder.
        handler.ClientCertificates.AddRange(_certificates);
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<AdnPage> GetPageAsync(long lastNsu, CancellationToken cancellationToken)
    {
        if (lastNsu < 0) throw new ArgumentOutOfRangeException(nameof(lastNsu));
        var uri = $"{_baseUrl}/DFe/{lastNsu}?cnpjConsulta={Uri.EscapeDataString(_cnpj)}";
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            var code = ExtractErrorCode(body);
            if (code == "E2220")
                return new AdnPage("NENHUM_DOCUMENTO_LOCALIZADO", null, lastNsu, lastNsu, Array.Empty<AdnDocument>());
            if (code is not null)
                throw new AdnApiException($"A API do ADN interrompeu a distribuição (HTTP 404, {code}). O cursor foi preservado.", code, 404);

            try
            {
                var page = AdnResponseParser.Parse(body);
                if (page.Documents.Count == 0) return page;
            }
            catch (JsonException) { }
            throw new AdnApiException("A API retornou HTTP 404 sem o código esperado de fim da distribuição. O cursor foi preservado.", httpStatus: 404);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = ExtractErrorCode(body);
            var message = response.StatusCode switch
            {
                HttpStatusCode.BadRequest when code == "E2245" => "O Portal não autorizou o CNPJ informado. Confira se existe procuração eletrônica vigente para o titular do A1.",
                HttpStatusCode.BadRequest when code is "E2210" or "E2211" or "E2212" or "E2213" or "E2214" => "O Portal rejeitou o certificado A1 (inválido, expirado, revogado ou cadeia indisponível).",
                HttpStatusCode.BadRequest when code == "E2243" => "O Portal rejeitou o CNPJ de consulta. Confira o CNPJ informado e se o A1 tem o mesmo CNPJ-base ou procuração vigente.",
                HttpStatusCode.BadRequest when code == "E2244" => "A API rejeitou os parâmetros de identificação da consulta. Informe somente o CNPJ da empresa consultada.",
                HttpStatusCode.BadRequest when code == "E2246" => "O CNPJ informado foi rejeitado pelo Portal. Confira os 14 dígitos e o dígito verificador.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "O Portal não autorizou o certificado ou o CNPJ consultado.",
                _ => $"A API do ADN retornou HTTP {(int)response.StatusCode}" + (code is null ? "." : $" ({code})."),
            };
            throw new AdnApiException(message, code, (int)response.StatusCode);
        }

        try
        {
            var page = AdnResponseParser.Parse(body);
            if (page.Documents.Count == 0 && string.IsNullOrWhiteSpace(page.Status))
                throw new InvalidDataException("A API respondeu sem informar estado ou lote de documentos. O cursor foi preservado.");
            if (page.Documents.Any(document => document.Nsu <= lastNsu))
                throw new InvalidDataException("A API repetiu NSU já processado. O cursor foi preservado para evitar perda de documentos.");
            return page;
        }
        catch (JsonException)
        {
            throw new AdnApiException("A API retornou conteúdo incompatível com JSON. O cursor foi preservado.");
        }
    }

    public static string GetExpectedQueryType(AdnPage page) => page.QueryType switch
    {
        "Procuracao" => "Consulta autorizada por procuração.",
        "CnpjBase" => "Consulta autorizada pelo CNPJ-base.",
        "InscricaoCertificado" => "Consulta autorizada para o titular do certificado.",
        null or "" => "Tipo de autorização não informado pela API.",
        _ => $"Autorização informada pela API: {page.QueryType}.",
    };

    public static string? ExtractErrorCode(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (FindProperty(json.RootElement, "Erros") is { ValueKind: JsonValueKind.Array } errors)
            {
                foreach (var error in errors.EnumerateArray())
                    if (FindProperty(error, "Codigo") is { } code) return code.ToString();
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static JsonElement? FindProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return null;
    }

    public static string DescribeTransportFailure(HttpRequestException exception)
    {
        return GetTransportCategory(exception) switch
        {
            "unknown-credentials" => "O Windows/SChannel retornou 0x8009030D: não reconheceu a credencial privada do A1 no handshake TLS. O A1 passou no teste local de assinatura, mas o Portal não chegou a avaliar CNPJ ou procuração. Confira se o mesmo A1 está instalado no repositório Pessoal do Windows do usuário que executa o painel.",
            "tls" => "Falha na negociação TLS com o Portal Nacional. Confira se o A1 está válido e se o Windows consegue validar a conexão (internet e lista de revogação). Nenhum NSU foi avançado.",
            "dns" => "Não foi possível localizar o endereço do Portal Nacional. Confira sua internet, DNS ou proxy. Nenhum NSU foi avançado.",
            "proxy" => "O proxy da rede impediu a conexão segura com o Portal Nacional. Confira a configuração de proxy/firewall. Nenhum NSU foi avançado.",
            "secure-connection" => "A conexão TLS segura com o Portal Nacional falhou. Confira a validade do A1, a data/hora do Windows e o acesso à internet. Nenhum NSU foi avançado.",
            _ => "Não foi possível conectar à API do Portal Nacional. Confira a internet, proxy/firewall e o ambiente selecionado. Nenhum NSU foi avançado.",
        };
    }

    public static string GetTransportCategory(HttpRequestException exception)
    {
        var authenticationFailure = false;
        for (var cause = exception.InnerException; cause is not null; cause = cause.InnerException)
        {
            if (cause is Win32Exception win32 && win32.NativeErrorCode == -2146893043) return "unknown-credentials";
            if (cause is AuthenticationException) authenticationFailure = true;
        }
        if (authenticationFailure) return "tls";

        return exception.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "dns",
            HttpRequestError.ProxyTunnelError => "proxy",
            HttpRequestError.SecureConnectionError => "secure-connection",
            _ => "connection",
        };
    }

    public int CertificateCount => _certificates.Count;
    public bool HasClientAuthentication => HasClientAuthenticationUsage(_certificate);
    public string PrivateKeySource => _privateKeySource;
    public bool PrivateKeyUsable => _privateKeyUsable;

    public static string GetSafeTransportDetail(HttpRequestException exception)
    {
        var parts = new List<string> { exception.HttpRequestError.ToString() };
        for (var cause = exception.InnerException; cause is not null && parts.Count < 5; cause = cause.InnerException)
        {
            var detail = $"{cause.GetType().Name}:0x{cause.HResult:X8}";
            if (cause is SocketException socket) detail += $":socket-{(int)socket.SocketErrorCode}";
            else if (cause is Win32Exception win32) detail += $":win32-{win32.NativeErrorCode}";
            parts.Add(detail);
        }
        return string.Join("/", parts);
    }

    private static bool HasClientAuthenticationUsage(X509Certificate2 certificate)
    {
        var usage = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        return usage?.EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>()
            .Any(oid => oid.Value == "1.3.6.1.5.5.7.3.2") == true;
    }

    private static X509Certificate2? FindInstalledCertificate(X509Certificate2 pfxCertificate)
    {
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            return store.Certificates.Cast<X509Certificate2>()
                .FirstOrDefault(item => item.HasPrivateKey &&
                    item.Thumbprint.Equals(pfxCertificate.Thumbprint, StringComparison.OrdinalIgnoreCase) &&
                    CanSignWithPrivateKey(item));
        }
        catch (CryptographicException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool CanSignWithPrivateKey(X509Certificate2 certificate)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        byte[]? signature = null;
        try
        {
            using (var rsa = certificate.GetRSAPrivateKey())
            {
                if (rsa is not null)
                {
                    signature = rsa.SignData(challenge, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    using var publicKey = certificate.GetRSAPublicKey();
                    return publicKey?.VerifyData(challenge, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) == true;
                }
            }

            using (var ecdsa = certificate.GetECDsaPrivateKey())
            {
                if (ecdsa is not null)
                {
                    signature = ecdsa.SignData(challenge, HashAlgorithmName.SHA256);
                    using var publicKey = certificate.GetECDsaPublicKey();
                    return publicKey?.VerifyData(challenge, signature, HashAlgorithmName.SHA256) == true;
                }
            }
            return false;
        }
        catch (CryptographicException) { return false; }
        finally
        {
            CryptographicOperations.ZeroMemory(challenge);
            if (signature is not null) CryptographicOperations.ZeroMemory(signature);
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        foreach (var certificate in _certificates) certificate.Dispose();
    }
}
