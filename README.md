# Painel local de NFS-e emitidas

Baixe os XMLs das notas de serviço emitidas por um CNPJ no Ambiente de Dados Nacional (ADN). O painel roda no Windows, abre no navegador e organiza os arquivos por empresa e mês. A consulta usa um certificado A1 autorizado.

[Como usar](#como-usar) · [Compilar e gerar o instalador](#compilar-e-gerar-o-instalador) · [Guia de integração](docs/transferencia.md)

## Como usar

1. Abra o atalho **Portal NFS-e** após a instalação. Na versão portátil, execute `NfsePainel.exe` na pasta publicada.
2. Informe o **CNPJ** e confira o período. O padrão é o **mês anterior completo**, com datas editáveis.
3. Escolha **Produção** para a consulta fiscal ou **Produção Restrita** para testes. Selecione o A1 (`.pfx` ou `.p12`) e digite a senha no painel.
4. Clique em **Consultar Portal Nacional**. Ao terminar, clique em **Abrir pasta** para acessar os XMLs do período.

O A1 precisa estar autorizado para o CNPJ. Para consultar outro CNPJ-base, o titular do certificado precisa de procuração eletrônica válida. O painel usa o certificado e a senha durante a execução, sem gravá-los em disco.

## Onde ficam os XMLs

A pasta padrão é `Documentos/NFS-e`. Você pode escolher outro destino antes da consulta.

```text
NFS-e/
├── Produção/<CNPJ>/<AAAA-MM>/<CHAVE>.xml
├── Produção restrita/<CNPJ>/<AAAA-MM>/<CHAVE>.xml
└── .controle-adn/
    ├── cache/
    └── logs/
```

O ADN entrega documentos em sequência pelo **NSU** (Número Sequencial Único). O painel salva o último NSU por CNPJ e ambiente, guarda as notas emitidas no cache e exporta os XMLs que correspondem às datas escolhidas. Ao repetir a consulta, retoma do ponto salvo.

| O que apareceu | O que conferir |
| --- | --- |
| Consulta concluída com zero documentos novos | O Portal pode ter retornado uma fila vazia após o último NSU. As notas já armazenadas continuam disponíveis para o período correspondente. |
| Lista de XMLs do período vazia | Confira o CNPJ, as datas, o ambiente e a pasta de saída. O cache pode conter notas de outros meses. |
| Falha de conexão ou autorização | Abra **Logs de diagnóstico** e confira a etapa e o código. `E2245` indica que o Portal não encontrou procuração válida. |

## Compilar e gerar o instalador

No Windows x64, com o **SDK do .NET 8**, execute na raiz do repositório:

```powershell
dotnet build .\NfsePainel.csproj -c Release
dotnet run --project .\NfsePainel.csproj
```

O console informa o endereço local `http://127.0.0.1:<porta>/`. Use esse endereço se o navegador não abrir automaticamente.

Para gerar `Instalar_Portal_NFSe.exe` com o runtime incluído:

```powershell
.\installer\Build-Installer.ps1 -OutputDirectory (Join-Path (Split-Path -Parent $PWD.Path) "Instalador-NFSe")
```

O instalador cria atalhos na Área de Trabalho e no Menu Iniciar. O script usa o compilador do .NET Framework disponível no Windows. Veja os [requisitos e as opções de publicação](docs/transferencia.md#2-executar-compilar-e-empacotar).

## Integrar a outro projeto

| Parte | Onde encontrar |
| --- | --- |
| Certificado, consulta ao ADN e leitura de lotes | [`src/`](src/) |
| Rotas do servidor local | [`Program.cs`](Program.cs) |
| Interface no navegador | [`wwwroot/`](wwwroot/) |
| Instalador e desinstalador | [`installer/`](installer/) |
| Verificações locais | [`tests/`](tests/) e [`adn-tests/`](adn-tests/) |

O [guia de transferência](docs/transferencia.md) explica as rotas locais, o cache, o controle de NSU, a migração entre PCs e a homologação com certificado autorizado.
