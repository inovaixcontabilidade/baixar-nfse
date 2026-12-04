# Painel local de NFS-e emitidas

## Objetivo

Aplicativo Windows com painel HTML local para consultar a API de distribuição do ADN usando o A1 do contador e guardar os XMLs das NFS-e emitidas por uma empresa. O período inicial é o mês fechado anterior (ex.: em dezembro, 1–30 de novembro); início e fim podem ser alterados.

## Abordagem

Serviço ASP.NET Core local em .NET 8, publicado como executável Windows, com interface HTML/CSS/JavaScript servida pelo próprio aplicativo. A comunicação mTLS com o ADN e o arquivo PFX ficam no computador. Não haverá emissão de notas, envio de dados para terceiros, nem persistência do PFX ou da senha.

## Fluxo e dados

- O usuário informa CNPJ, certificado A1 `.pfx`/`.p12`, senha em campo transitório, período e pasta de saída.
- O backend chama a API ADN de contribuintes com `cnpjConsulta`, percorre NSUs conforme a resposta oficial e guarda um cursor local por CNPJ/ambiente para permitir retomada.
- Os XMLs são descompactados, validados como NFS-e e filtrados pelo CNPJ em `<emit>`. Um cache local separado por ambiente preserva os documentos emitidos para permitir pesquisas de outro período; somente XMLs dentro do intervalo inclusivo são exportados para `Ambiente/CNPJ/AAAA-MM/chave-de-acesso.xml`, sem sobrescrever conteúdo divergente.
- O cursor só avança após cada lote ter sido processado e persistido. Repetições são idempotentes; botão de cancelamento interrompe entre lotes.
- A primeira consulta parte de NSU 0 se não existir cursor; como a API não oferece filtro por data, a busca inicial percorre os documentos disponíveis e só exporta os que correspondem ao intervalo. Consultas posteriores retomam do cursor.

## Segurança e limites

- Listener apenas em loopback; autenticação do contribuinte ocorre por mTLS com o certificado selecionado pelo usuário.
- Senha e bytes do PFX permanecem apenas em memória e não entram em logs, URL, configuração ou arquivos temporários.
- O titular do A1 precisa ser representante legal, ter CNPJ-base compatível ou procuração vigente para o CNPJ consultado.
- Produção Restrita e Produção ficam selecionáveis. Testes locais não provam autorização nem funcionamento no portal real.
- A API distribui por NSU, não por data; período é filtro local do XML. A execução real precisa validar o formato atual de resposta da Swagger e o certificado autorizado.
