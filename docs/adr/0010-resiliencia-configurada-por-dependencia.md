# ADR-0010: Resiliência configurada por dependência, com stand-in processing

- **Status:** Aceita
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

O template do Aspire aplica um pipeline de resiliência padrão a todo `HttpClient`. A chamada à rede de
cartões tem requisitos específicos: orçamento total de latência, retries limitados e um comportamento
de negócio quando a rede está indisponível. Remover o pipeline padrão cliente a cliente exigiria a API
`RemoveAllResilienceHandlers`, marcada como experimental.

## Decisão

1. Desativar o pipeline padrão no `ServiceDefaults`. Cada dependência declara a própria resiliência.
2. Pipeline da rede de cartões (de fora para dentro):

| Estratégia | Configuração |
| --- | --- |
| Timeout total | 800 ms |
| Retry | Até 2 tentativas, backoff exponencial com jitter, a partir de 50 ms |
| Circuit breaker | Abre com 50% de falhas em 10 s (mínimo de 20 chamadas), fica aberto por 15 s |
| Timeout por tentativa | 300 ms |

3. **Stand-in processing (STIP):** com a rede indisponível, compras abaixo de 50 € são aprovadas pelo
   emissor e marcadas com `stand_in = 1`; as demais são recusadas com `NETWORK_UNAVAILABLE`.
4. Nenhuma API experimental no caminho crítico.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Manter o pipeline padrão para todos | Timeouts e retries genéricos, inadequados ao orçamento de 800 ms |
| `RemoveAllResilienceHandlers` por cliente | API experimental (`EXTEXP0001`), sujeita a mudança |
| Recusar tudo com a rede fora | Pior experiência do cliente para valores de baixo risco |

## Consequências

**Positivas**

- No experimento de 2026-11-25 (rede com 2 s de latência), o circuito abriu e as chamadas passaram de
  ~800 ms para ~0,015 ms, com 20 compras aprovadas via STIP.
- Serviços novos não herdam resiliência implícita: a configuração é sempre explícita e revisável.

**Negativas e riscos**

- O circuit breaker fica dentro do retry, então os retries contam para o `MinimumThroughput` e
  aceleram a abertura do circuito.
- A chamada à rede ocorre dentro da transação SQL; com a rede lenta, conexões ficam ocupadas por até
  800 ms e o pool pode se esgotar sob carga.
- O STIP assume risco de crédito e fraude para compras pequenas.

**Quando revisitar**

- Nos testes de carga (Etapa 7), se o pool de conexões se esgotar com a rede lenta: avaliar chamar a
  rede antes de abrir a transação.

## Referências

- `src/services/authorization/Program.cs`, `NetworkClient.cs`
- `docs/experiments/2026-11-25-rede-lenta.md`
