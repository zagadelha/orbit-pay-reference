# ADR-0011: Ambiente efêmero e replay gravado em vez de ambiente 24/7

- **Status:** Aceita
- **Data:** 2026-12-07
- **Decisores:** Marcio Gadelha

## Contexto

O objetivo público da PoC é mostrar o comportamento da arquitetura sob carga: 1 milhão de clientes,
cerca de 10 milhões de autorizações por mês (média de 3,9 TPS) e picos de 500 TPS, com a rede de
cartões falhando no meio do teste. A [ADR-0003](0003-container-apps-na-poc-e-aks-como-alvo.md)
propunha manter a PoC no ar 24/7 no Azure Container Apps.

Um ambiente sempre ligado tem custo recorrente (SQL, Cosmos DB, Event Hubs, Service Bus e réplicas
mínimas), mas não mostra nada de relevante na maior parte do tempo: sem tráfego, os painéis ficam
vazios. Gerar tráfego sintético contínuo só para manter os painéis vivos aumentaria o custo e
processaria dados sem propósito. O projeto é individual, com orçamento pessoal.

## Decisão

Executar o teste de carga uma vez, num ambiente efêmero, gravar a telemetria e publicar a execução
como um replay estático. Não há ambiente permanente.

1. O ambiente sobe a partir do AppHost do Aspire: localmente no Docker Desktop ou, para volumes
   maiores, numa VPS alugada por horas e destruída ao final.
2. O k6 gera a carga (cenários steady, peak e spike) e injeta o caos na rede de cartões.
3. Os serviços exportam métricas por OTLP ao Prometheus. Ao final, o `tools/run-exporter` lê a
   janela do teste e gera o `frontend/replay/run.json`.
4. A reconciliação (cobranças duplicadas, divergências SQL × Cosmos × Loyalty, saldos negativos) é
   medida após o teste e entra no `run.json` pelo `--script`.
5. O replay (`frontend/replay/index.html`) é uma página estática que reproduz a execução. Junto com o
   vídeo e o repositório, é o material publicado.
6. Uma demonstração ao vivo, quando necessária, usa o mesmo caminho: `azd up` no Azure Container
   Apps, demonstração e `azd down` no mesmo dia. O AKS continua documentado como alvo de produção.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Azure Container Apps 24/7 (ADR-0003) | Custo recorrente com os serviços gerenciados; painéis vazios sem tráfego |
| VPS permanente com Docker/Podman | Custo menor, mas ainda recorrente; exige patching e exposição pública de Grafana e APIs |
| Tráfego sintético contínuo | Custo e processamento permanentes sem informação nova após a primeira execução |
| Apenas capturas de tela e vídeo | Não deixa explorar a execução nem conferir os números; o replay mantém os dados navegáveis |

## Consequências

**Positivas**

- Custo zero fora das execuções; cada execução custa horas de infraestrutura e pode ser medida.
- O resultado é reproduzível e versionado: o `run.json` oficial fica no repositório junto com o
  código que o gerou.
- Nenhum endpoint, Grafana ou banco fica exposto na internet.

**Negativas e riscos**

- O replay mostra uma execução passada, não o sistema ao vivo. A página deixa isso explícito
  ("Gravação de teste real").
- O deploy no Azure é exercitado com menos frequência. Mitigação: manter o `azd up` funcionando e
  registrar a última data em que foi testado.
- Resultados locais dependem da máquina. A capacidade do ambiente é registrada no `run.json` e a
  extrapolação para 500 TPS é explicada em `docs/capacity-planning.md`.

**Quando revisitar**

- Se for necessário um ambiente compartilhado por outras pessoas ou testes recorrentes (por exemplo,
  um teste de carga em cada release).
- Se surgirem créditos de nuvem que cubram um ambiente permanente sem custo pessoal.

## Referências

- [ADR-0003](0003-container-apps-na-poc-e-aks-como-alvo.md), substituída por esta ADR
- `tools/run-exporter` e `frontend/replay`
- `docs/capacity-planning.md`
