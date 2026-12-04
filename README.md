# Painel local de NFS-e emitidas

Painel Windows para consultar a distribuição do Ambiente de Dados Nacional (ADN) e arquivar localmente os XMLs das NFS-e emitidas pela empresa.

## Iniciar

1. Execute `NfsePainel.exe` (ou `Start.bat`). O programa abre o painel no navegador em um endereço `http://127.0.0.1:<porta>`.
2. Informe o CNPJ da empresa e confira o período. O padrão é o mês fechado anterior; as datas podem ser editadas.
3. Selecione Produção ou Produção Restrita, o A1 `.pfx`/`.p12` do contador e informe a senha apenas no campo do painel.
4. Clique em **Consultar Portal Nacional**. Ao concluir, use **Abrir pasta** para conferir os XMLs.

## Arquivos e retomada

Os XMLs do período selecionado são organizados em `Pasta escolhida\Produção\CNPJ\AAAA-MM\CHAVE.xml` ou `Pasta escolhida\Produção restrita\CNPJ\AAAA-MM\CHAVE.xml`. A pasta `.controle-adn` guarda o ambiente, CNPJ, último NSU e cache local separado por ambiente para permitir trocar o período sem percorrer novamente toda a distribuição. O PFX e a senha não são salvos.

O botão **Abrir logs de diagnóstico** abre `Pasta escolhida\.controle-adn\logs`. Os arquivos JSONL registram horário, ambiente, etapa, NSU, status HTTP, código de erro da API e categoria técnica. Não registram CNPJ, dados/nome do certificado, senha, XML, corpo das respostas ou texto de exceções.

A API do ADN trabalha por NSU, não oferece filtro de datas nessa consulta. O primeiro acesso pode percorrer muitos documentos disponíveis. O painel valida o CNPJ do emitente, mantém XMLs em cache local e exporta para a pasta principal somente os documentos dentro das datas escolhidas. As próximas consultas retomam o NSU salvo na pasta escolhida.

## Autorização

O certificado precisa estar apto para autenticação mTLS e autorizado para consultar o CNPJ. Para empresa sem CNPJ-base compatível com o A1, a Receita Federal exige procuração eletrônica vigente para o titular do certificado. A API informa o tipo de autorização obtido.

## Documentação e validação

Consulte o [guia de transferência](docs/transferencia.md) para requisitos, build, instalador, API local e validação. O pacote Windows x64 inclui o runtime. O resultado de uma consulta depende do certificado, da autorização e dos documentos disponíveis no ADN.

## Desenvolver

```powershell
dotnet run --project .\NfsePainel.csproj
dotnet run --project .\tests\PortalNfseRules.Tests.csproj
dotnet run --project .\adn-tests\AdnResponseTests.csproj
```
