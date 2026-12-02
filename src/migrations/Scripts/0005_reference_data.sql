CREATE TABLE customers (
    customer_id BIGINT      NOT NULL PRIMARY KEY,
    segment     VARCHAR(10) NOT NULL,   -- MASS | PREMIUM | BUSINESS
    region      VARCHAR(20) NOT NULL,
    created_at  DATETIME2   NOT NULL
);

CREATE TABLE merchants (
    merchant_id VARCHAR(40) NOT NULL PRIMARY KEY,
    mcc         CHAR(4)     NOT NULL,
    region      VARCHAR(20) NOT NULL
);

-- Histórico gerado não passa pela outbox nem gera pontos
ALTER TABLE authorizations
    ADD is_historical BIT NOT NULL CONSTRAINT df_authorizations_is_historical DEFAULT 0;