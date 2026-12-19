# ADR-0005: DbUp e Dapper no acesso a dados do caminho crítico

- **Status:** Aceita
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

O caminho crítico depende de SQL preciso: débito condicional e atômico
(`UPDATE ... WHERE available >= @amount`), leitura da outbox com `UPDLOCK, READPAST` e índices
filtrados. Sob 500 TPS, é preciso saber exatamente quais comandos chegam ao banco.

## Decisão

Usar **DbUp** para migrations (scripts `.sql` numerados, embutidos na DLL e aplicados por um projeto
que roda antes dos serviços) e **Dapper** para acesso a dados nos serviços do caminho crítico.

Regras:

- Um script aplicado nunca é editado; mudanças entram em um script novo.
- Parâmetros para colunas `VARCHAR` usam `DbString` com `IsAnsi = true` e o tamanho da coluna.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| EF Core com migrations geradas | SQL gerado e change tracking dificultam o controle fino do caminho crítico |
| Scripts manuais sem ferramenta | Sem histórico de versões aplicadas nem execução automática |

## Consequências

**Positivas**

- Cada decisão de SQL fica explícita e revisável no repositório.
- O mesmo `DatabaseMigrator` é usado pelo AppHost e pelos testes com Testcontainers.

**Negativas e riscos**

- Mais código manual para operações simples de CRUD.
- Armadilhas que o ORM esconderia ficam visíveis. Exemplo: strings enviadas como `NVARCHAR` contra
  colunas `VARCHAR` forçaram varredura e causaram deadlock sob concorrência (corrigido com `DbString`).

**Quando revisitar**

- Para serviços administrativos com muito CRUD, onde EF Core pode ser adotado com sua própria ADR.

## Referências

- `src/migrations`
- [Deadlock com parâmetros NVARCHAR](../experiments/2026-12-19-deadlock-nvarchar.md), reconstruído em 2026-12-19
