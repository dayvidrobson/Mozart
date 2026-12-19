# Mozart: protótipo da evolução

Protótipo navegável da evolução do Mozart (FraudSys). Cobre:

- construtor de regras;
- versionamento com aprovação de 4 olhos e rollback;
- workflow visual e em código;
- simulador de workflow;
- bureaus versionados, com campos e custos;
- campos de entrada.

Os dados de teste já vêm preenchidos.

- `backend/`: Crud API em ASP.NET Core (minimal APIs) com EF Core, PostgreSQL e Microsoft RulesEngine.
- `frontend/`: Angular 19.
- `docs/proposta-v2/`: o esquema proposto (`schema.sql`, `esquema.html`).

## Como rodar

### Com Docker (mais simples)

```bash
docker compose up --build
```

Abra http://localhost:8080. Na primeira subida, a API cria o banco a partir de `backend/db/schema.sql` e carrega os dados de teste.

### Local (para desenvolver)

Pré-requisitos: .NET 8 SDK, Node 20 ou mais novo e um PostgreSQL com usuário e senha `mozart`, banco `mozart`.

```bash
# API em http://localhost:5080 (cria o esquema e os dados se o banco estiver vazio)
cd backend/src/Mozart.Api && dotnet run

# Front em http://localhost:4200 (o /api vai para a 5080 pelo proxy)
cd frontend && npm install && npm start
```

Para começar do zero, apague e recrie o banco `mozart`. A API recarrega tudo na próxima subida.

Testes do motor de regras:

```bash
cd backend && dotnet test
```

## Usuários de teste

O login do Cognito está simulado: o seletor "Usuário (teste)", no topo, manda o cabeçalho `X-User-Id`.

| Usuário | Papel | O que pode fazer |
|---|---|---|
| Ana Souza | Autor | Cria e edita; envia para aprovação. Não aprova. |
| Bruno Lima | Autor e Aprovador | Edita e aprova o que outra pessoa enviou. |
| Carla Mendes | Aprovadora | Aprova, rejeita ou pede ajustes. |
| Administrador | Admin | Tudo. |

Regras de aprovação:

| O que muda | Aprovações | Rollback |
|---|---|---|
| Política | 2 | 1 |
| Workflow | 1 | 1 |
| Bureau | 1 | imediato, sem aprovação |

Quem envia não aprova o próprio pedido. "Pedir ajustes" devolve a versão para rascunho e, quando o autor reenvia, o mesmo pedido reabre.

## Parceiros e usuários

- **Parceiros** (menu Parceiros): cada parceiro tem:
  - dados e prioridade na fila;
  - Client IDs do Cognito (criar e revogar);
  - vínculos com workflows por produto e canal (síncrono, assíncrono ou os dois);
  - webhooks de resposta (o segredo fica só como referência ARN);
  - bureaus contratados.
- **Usuários** (menu Usuários): convite, papéis e situação (ativo, convidado, desativado), com a atividade de cada pessoa. Usuário desativado perde o acesso na hora.
- Só o Administrador altera essas duas telas; os outros papéis só consultam. As mudanças valem na hora (sem aprovação) e ficam na auditoria.
- Ninguém altera os próprios papéis, e sempre sobra pelo menos um administrador ativo.

## Cenários já carregados

- **Aprovações abertas:**
  - EmailAgePolicy v3: inclui a cidade C e manda EaReason para análise manual. Os 4 testes passam.
  - FIDC v2: inclui Documentoscopia.
  - Blacklist v3: o bureau ganha o campo MatchSource.
- **PME Completo v2:**
  - Blacklist e Score rodam em paralelo, com junção.
  - Boa Vista é a contingência do Serasa: simule o Serasa em "Timeout".
  - Experimente também Blacklist com `"Match": true`.
- **Conta PF - Jornada Completa (exemplo completo):**
  - validação de entrada → políticas 01 a 05 em série, ligadas por "Qualquer outro" → 06 ConsolidacaoRiscoPolicy → fim.
  - Condição de parada (v2): `run.Rejected >= 1 || run.Pending >= 3`, encerra com o consolidado. Simule a Blacklist com `"Match": true` e o fluxo para na política 02.
  - A política 06 decide olhando o resultado das anteriores (`context.Policies.EmailAgePolicy.Result == "PENDING"` etc.).
- **Adquirência (Redirecionamento de Workflows):** workflow de workflows, na tela própria. A primeira rota verdadeira escolhe a jornada:
  - `"Product": "PIX"` vai para o FIDC;
  - `Amount > 100000` vai para o PME;
  - `"Product": "CONTA_PF"` vai para a Conta PF - Jornada Completa;
  - consórcio com CNPJ vai para Consórcios (rota em código);
  - o resto vai para Cartões.
- **Consórcios:** chama a Receita direto, como passo de bureau, com caminhos de falha. A MatchlistPolicy está fixada na v1.
- **Rascunho:** RendaMinimaPolicy, nunca publicada.

## Condição de parada, resultado entre políticas e redirecionamento

- **Condição de parada** (por versão de workflow, coluna `WorkflowVersions.StopCondition`). O Maestro avalia depois de cada decisão (política, sub-workflow, junção). Se for verdadeira, encerra ali:

  | Modo | O que faz |
  |---|---|
  | Sem condição | Segue as ligações do desenho |
  | Primeira reprovação | Encerra Reprovado na primeira política que reprovar |
  | Primeira reprovação ou análise | Encerra na primeira decisão que não for Aprovado |
  | Personalizada | Expressão com `run.Rejected`, `run.Pending`, `run.Approved`, `run.Errors`, `run.Last`, `run.LastStep`, `context.Policies.*` e `input.*`; encerra com Consolidado, o resultado da decisão, ou um fixo |

  Para rodar as políticas 01, 02, 03… em sequência, ligue cada uma na próxima pela saída **"Qualquer outro"**. O fim **Consolidado** devolve o pior resultado (Reprovado > Análise > Aprovado).
- **Resultado de uma política em outra:** cada política que roda grava `context.Policies.<Nome>.Result`, `.DecidedBy` (regra que decidiu) e `.Executed`. As políticas seguintes leem isso no construtor (grupo "Resultado de outras políticas") ou em código. A que ainda não rodou vale `NOT_RUN`. Nos testes da política, informe o `context` no JSON.
- **Redirecionamento de Workflows:** é um workflow do tipo `ROUTER` (`Workflow.Kind`) com um único passo de redirecionamento. Tem menu próprio, rotas em ordem (construtor ou código), jornada padrão, simulação, versão e aprovação. O parceiro se vincula a ele como a um workflow.
- **Configuração no fluxo:** clique numa caixa (ou linha da lista) para abrir o modal do passo.
- **CodeMirror:** regras em código, validações de entrada, rotas e condição de parada usam CodeMirror 6:
  - autocomplete (Ctrl+Espaço) com os campos do catálogo;
  - destaque de sintaxe C#;
  - validação ao vivo pelo mesmo compilador do back (`/rules/compile` e `/workflows/check-expression`), com sublinhado no ponto do erro.

## Decisões deste protótipo

- **Motor de regras:** a escolha não aparece no front. Toda política usa o `RULES_ENGINE` por padrão no back, e a tabela `RuleEngines` continua pronta para o Roslyn.
- **Kafka e microsserviços:** ficam fora do protótipo. O simulador roda o workflow dentro da API, como o Maestro faria: resolve as versões, chama as políticas e aplica timeout e contingência. Você escolhe o que cada bureau responde.
- **Timeout, cache e contingência por bureau:** ficam na configuração do passo de política (`Steps.Config.bureaus`). Isso substitui a antiga seção 3 do workflow.
- **.NET 8:** o código não usa nada exclusivo do .NET 8 e deve compilar em .NET 6 trocando o `TargetFramework` e as versões dos pacotes.
