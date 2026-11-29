-- Saldo de pontos por conta
CREATE TABLE loyalty_points (
    account_id BIGINT    NOT NULL PRIMARY KEY,
    points     BIGINT    NOT NULL DEFAULT 0,
    updated_at DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT ck_loyalty_points_non_negative CHECK (points >= 0)
);

-- Eventos já aplicados, por consumidor (idempotência de efeitos não idempotentes)
CREATE TABLE processed_events (
    consumer     VARCHAR(50)      NOT NULL,
    event_id     UNIQUEIDENTIFIER NOT NULL,
    processed_at DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT pk_processed_events PRIMARY KEY (consumer, event_id)
);