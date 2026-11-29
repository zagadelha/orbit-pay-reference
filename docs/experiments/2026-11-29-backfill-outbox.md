Sintoma: a reconciliação mostrou 135 × 1335 pontos.
Causa: o stream não tinha o histórico (Kafka sem persistência, análogo à retenção do Event Hubs).
Correção: republicação pela outbox, segura porque os consumidores são idempotentes.
Decisão: a outbox é a fonte da verdade dos eventos, e o backfill de um consumidor novo se faz por ela. Isso vira uma ADR.