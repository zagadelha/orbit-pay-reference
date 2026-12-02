| Etapa | Linhas | Tempo (s) | Linhas/s |
| --- | ---: | ---: | ---: |
| customers | 1.000.000 | 4,2 | 239.487 |
| accounts | 1.000.000 | 5,1 | 196.633 |
| cards | 1.299.579 | 10,5 | 123.749 |
| merchants | 50.000 | 0,1 | 378.777 |
| authorizations (historico) | 1.000.000 | 8,8 | 113.397 |
| Reconstrucao dos indices | 0 | 2,1 | - |
| Revalidacao das constraints | 0 | 0,4 | - |
| Exportacao de cartoes para o k6 | 50.000 | 0,1 | 860.446 |
| **Total** | | **31,2** | |
 
| Tabela | Linhas | Espaco (MB) |
| --- | ---: | ---: |
| cards | 1.299.583 | 183,1 |
| authorizations | 1.000.109 | 176,4 |
| accounts | 1.000.003 | 85,1 |
| customers | 1.000.000 | 41,5 |
| merchants | 50.000 | 1,8 |
 
Cartoes exportados para C:\projects\.claude\orbit-pay-reference\load-tests\data\cards.csv


# System Config:
Processor:	AMD Ryzen 5 5600G with Radeon Graphics, 3901 Mhz, 6 Core(s), 12 Logical Processor(s)
Installed Physical Memory (RAM):	32 GB
WSL Memory (RAM):   16 GB


## Achado: chave aleatória em `cards`

A chave primária `card_token` é um hash aleatório. Na carga em massa, cada lote cai em
pontos aleatórios do índice clusterizado, o que divide páginas: a carga de `cards` foi
duas vezes mais lenta que a de `customers` (124 mil × 239 mil linhas/s).

| Momento | Espaço | Ocupação das páginas | Páginas |
| --- | ---: | ---: | ---: |
| Logo após a carga | 183,1 MB | não medido | não medido |
| Após REBUILD | 145,8 MB | 99,5% | 10.654 |
| Após REBUILD com FILLFACTOR 90 | 161,0 MB | 90,5% | 11.712 |

Decisões:
- O gerador compacta `cards` ao final da carga (REBUILD, sem fillfactor): cartões novos são raros.
- FILLFACTOR abaixo de 100% e manutenção periódica ficam para tabelas com chave aleatória e
  inserção frequente, como `idempotency_keys` (uma linha por autorização).
- Toda chave larga se repete nos índices secundários: `ix_cards_account` ocupa 60 MB por
  carregar o token. Alternativa a avaliar: chave interna BIGINT + índice único no token.

## Desempenho da API com volume

Com 1,3 milhão de cartões: `SELECT` do cartão em 1,15 ms; `POST /v1/authorizations` em 65 ms,
dos quais ~40 ms são a latência simulada da rede de cartões.


## Projeção de crescimento (`authorizations`)

Base: ~176 MB por milhão de autorizações, incluindo índices.

| Período | Autorizações | Espaço estimado |
| --- | ---: | ---: |
| 1 mês | 10 milhões | ~1,8 GB |
| 12 meses | 120 milhões | ~21 GB |

Não inclui `idempotency_keys` e `outbox`, que crescem no mesmo ritmo e precisam de retenção.



