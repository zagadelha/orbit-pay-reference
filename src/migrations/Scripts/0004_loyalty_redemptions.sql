CREATE TABLE loyalty_redemptions (
    redemption_id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,   -- idempotência do comando
    account_id    BIGINT           NOT NULL,
    points        BIGINT           NOT NULL,
    status        VARCHAR(20)      NOT NULL,               -- COMPLETED | REJECTED
    reason        VARCHAR(40)      NULL,
    requested_at  DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    completed_at  DATETIME2        NULL
);
CREATE INDEX ix_loyalty_redemptions_account ON loyalty_redemptions(account_id, requested_at);