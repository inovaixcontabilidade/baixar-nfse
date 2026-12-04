# Guia de transferência do Painel local de NFS-e

## 1. O que o projeto faz

O painel consulta o Ambiente de Dados Nacional (ADN) com um certificado A1, identifica as NFS-e emitidas pelo CNPJ informado e salva os XMLs originais no computador. O intervalo padrão é o mês anterior completo, com início e fim editáveis e inclusivos. A interface abre no navegador e é servida pelo próprio aplicativo Windows.

## 2. Executar, compilar e empacotar

O pacote de transferência contém `Portal_NFSe_Local/` com o projeto completo e `Instalador/` com o executável pronto. No Windows x64, execute `Instalar_Portal_NFSe.exe` e abra o atalho **Portal NFS-e**. O instalador publica o painel com o runtime .NET 8 incluído e instala por usuário. A consulta requer internet e o A1 autorizado deve ser selecionado pelo operador.

Para desenvolver, instale o SDK .NET 8 e abra o PowerShell na pasta `Portal_NFSe_Local`:

```powershell
dotnet build .\NfsePainel.csproj -c Release
dotnet run --project .\NfsePainel.csproj
```

O console informa o endereço local `http://127.0.0.1:<porta>/`. Se o navegador não abrir automaticamente, use esse endereço. Fechar o processo encerra o painel.

Para publicar uma pasta portátil ou gerar o instalador, use um destino fora da árvore do projeto:

```powershell
dotnet publish .\NfsePainel.csproj -c Release -r win-x64 --self-contained true -o ..\PainelNfse-Portatil
.\installer\Build-Installer.ps1 -OutputDirectory (Join-Path (Split-Path -Parent $PWD.Path) 'Instalador-Rebuild')
```

A pasta portátil deve ser distribuída inteira, inclusive `wwwroot` e bibliotecas. O script do instalador usa o compilador do .NET Framework do Windows, em `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, para gerar o instalador e o desinstalador. A primeira publicação pode precisar restaurar os pacotes de runtime. Feche o painel instalado antes de atualizar. O desinstalador remove o programa e os atalhos. Use uma pasta de saída para os XMLs fora da pasta de instalação.

## 3. Mapa do código

| Arquivo ou pasta | Responsabilidade |
| --- | --- |
| `NfsePainel.csproj` | Projeto ASP.NET Core .NET 8, ícone e publicação dos recursos da interface. |
| `Program.cs` | Servidor local, validação de origem, rotas, abertura do navegador e do Explorer. |
| `wwwroot/` | HTML, CSS e JavaScript. Envio do formulário, cancelamento, progresso e lista de XMLs. |
| `src/AdnClient.cs` | A1, autenticação mTLS, requisições ao ADN e classificação de erros. |
| `src/AdnResponseParser.cs` | Leitura do lote JSON e decodificação de XML, Base64 e GZip. |
| `src/ScanCoordinator.cs` | Consulta em lotes, controle de uma execução ativa, cursor, cancelamento e estado da tela. |
| `src/NfseRules.cs` | Dígitos verificadores do CNPJ, período padrão e leitura de emitente/data de emissão. |
| `src/DownloadStore.cs` | Arquivamento, exportação por período, deduplicação e persistência do NSU. |
| `src/LocalDiagnosticLog.cs` | Diagnóstico JSONL com dados operacionais. |
| `tests/` e `adn-tests/` | Executáveis de teste para regras, parser, certificado sintético, logs e armazenamento. |
| `installer/` | Código do instalador e desinstalador, script de build e arquivos do ícone. |
| `docs/design.md` e `docs/implementation-plan.md` | Registros do desenho inicial. Use este guia e os fontes para o estado atual. |

## 4. Integração e persistência

1. A interface envia CNPJ, datas, ambiente, saída e A1 com senha ao servidor no mesmo computador. O backend abre o PFX em memória, verifica o uso de autenticação do cliente e a capacidade de assinatura. No Windows, pode reutilizar a chave do mesmo certificado já instalado no repositório pessoal do usuário. A conexão com o ADN usa HTTPS com certificado cliente.
2. `AdnClient` chama `GET /DFe/{NSU}?cnpjConsulta=<CNPJ>` em `https://adn.nfse.gov.br/contribuintes` ou `https://adn.producaorestrita.nfse.gov.br/contribuintes`. O manual prevê consulta ao próprio titular, ao mesmo CNPJ-base ou por procuração válida conforme o caso. O painel sempre envia o CNPJ consultado.
3. O cursor inicial é zero. Cada lote é decodificado e processado antes de salvar o último NSU, por CNPJ, ambiente e pasta de saída. O lote pode conter DF-e de diferentes tipos ou papéis. O painel arquiva apenas XMLs `NFSe` do padrão nacional com emitente igual ao CNPJ completo informado, data `dhEmi` interpretável e chave de 50 dígitos extraída de `infNFSe/@Id`.
4. O cache conserva as notas emitidas reconhecidas, inclusive de outros meses. O filtro por datas roda localmente. Arquivos idênticos são reaproveitados e arquivos divergentes para a mesma chave geram erro com preservação do original. Uma nova consulta retoma o cursor e a lista pode ser atualizada a partir do cache quando as datas mudam.

```text
<pasta de saída>/                      padrão: Documentos/NFS-e
├── Produção/<CNPJ>/<AAAA-MM>/<CHAVE>.xml
├── Produção restrita/<CNPJ>/<AAAA-MM>/<CHAVE>.xml
└── .controle-adn/
    ├── production-<CNPJ>.json         cursor de Produção
    ├── restricted-<CNPJ>.json         cursor de Produção Restrita
    ├── cache/<ambiente>/<CNPJ>/<AAAA-MM>/<CHAVE>.xml
    └── logs/scan-<AAAA-MM-DD>.jsonl
```

Para migrar os dados operacionais entre PCs autorizados, feche as consultas e copie juntos o cache, os cursores correspondentes e os XMLs exportados. Levar só o cursor pode fazer o painel retomar após notas que faltam no cache do destino.

## 5. API local e como reaproveitar

| Rota local | Contrato |
| --- | --- |
| `GET /api/defaults` | Datas iniciais, pasta padrão e endereços dos ambientes. |
| `POST /api/scans` | Recebe `cnpj`, `startDate`, `endDate`, `outputDirectory`, `environment`, `certificateFileName`, `certificateBase64` e `certificatePassword`. Responde `202` com o estado inicial. |
| `GET /api/scans/{id}` | Estado (`starting`, `running`, `completed`, `paused`, `cancelled` ou `failed`), mensagem, autorização, NSU, contadores e resultados. |
| `DELETE /api/scans/{id}` | Solicita cancelamento da consulta ativa. |
| `GET /api/documents` | Recebe CNPJ, datas, saída e ambiente. Exporta do cache e lista as notas do período. |
| `GET /api/xml` | Abre XML exportado por `cnpj`, `date`, `key`, `outputDirectory` e `environment`. |
| `POST /api/open-folder` e `POST /api/open-logs` | Recebem `{ "path": "..." }` e abrem a pasta correspondente no Explorer. |

Use datas `AAAA-MM-DD` e ambiente `production` ou `restricted`. Para reaproveitar em outro app Windows, incorpore `src/` e use `ScanCoordinator` para iniciar e acompanhar a consulta. Adapte as rotas de `Program.cs` e a interface às convenções do destino. Preserve a separação de ambiente e CNPJ, a ordem de gravação do NSU e a validação do XML. Se houver mais de uma instância, coordene a escrita na mesma pasta de saída. O bloqueio atual de consulta simultânea vale por processo.

As rotas foram feitas para uso local. Mantenha o serviço em `127.0.0.1`. Uma implantação em rede exige outro desenho de autenticação, autorização, gerenciamento de chaves e isolamento de dados. Não coloque PFX, senhas, XMLs fiscais, logs reais ou cursores de clientes em repositórios, artefatos de build ou fixtures de teste.

## 6. Verificação e suporte

```powershell
dotnet run --project .\tests\PortalNfseRules.Tests.csproj -c Release
dotnet run --project .\adn-tests\AdnResponseTests.csproj -c Release
```

Para homologar no projeto de destino, abra o painel, confira datas e pasta, execute uma consulta com A1 autorizado e notas conhecidas, confira os XMLs no período, repita a consulta e confirme o reaproveitamento do cursor e do cache. Teste também atualização de instalação com os dados fiscais fora da pasta do programa. Os testes com dados de exemplo cobrem regras locais. A experiência anterior em Produção confirmou recebimento e armazenamento, mas autorização, TLS e conteúdo disponível precisam ser verificados para cada cenário de destino.

| Sintoma | Como interpretar |
| --- | --- |
| Consulta concluída, zero analisados | A API pode ter retornado zero documentos novos a partir do NSU salvo. Confira `cursor.loaded` e `distribution.response.received`. |
| Houve XMLs novos, mas lista do período vazia | Confira as datas de emissão e o CNPJ dos XMLs em cache. Considere o ambiente e a pasta usados. |
| `E2220` | Fim da disponibilidade a partir do NSU informado. |
| `E2245` | O ADN rejeitou a consulta por ausência de procuração válida. |
| Falha de conexão ou TLS antes de HTTP | Confira `scan.failed`, a categoria, a cadeia do A1 e a conectividade do PC. |

Referências oficiais: [Manual ADN Contribuintes v1.1](https://www.gov.br/nfse/pt-br/biblioteca/documentacao-tecnica/documentacao-atual/manual-contribuintes-api-adn-snnfse-v1-1-20261103.pdf) e [APIs de Produção e Produção Restrita](https://www.gov.br/nfse/pt-br/biblioteca/documentacao-tecnica/apis-prod-restrita-e-producao).
