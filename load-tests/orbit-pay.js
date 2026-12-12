// Teste de carga do Orbit Pay: tráfego médio, pico com caos na rede de cartões e spike.
//
//   k6 run load-tests/orbit-pay.js                                   (execução completa, 12 min)
//   k6 run -e PEAK_TPS=20 -e TIME_SCALE=0.25 load-tests/orbit-pay.js  (smoke, 3 min)
//
// Rode a partir da raiz do repositório: o resumo é gravado em load-tests/results/.
// Os cartões vêm de load-tests/data/cards.csv (gerado pelo data-generator, fora do Git).

import http from "k6/http";
import { check, sleep } from "k6";
import { Counter } from "k6/metrics";
import { SharedArray } from "k6/data";
import exec from "k6/execution";
import { textSummary } from "https://jslib.k6.io/k6-summary/0.1.0/index.js";

const BASE_URL = __ENV.BASE_URL || "http://localhost:5194";
const SIM_URL = __ENV.SIM_URL || "http://localhost:5026";
const STEADY_TPS = Number(__ENV.STEADY_TPS || 4);       // 10M/mês ≈ 3,9 TPS
const PEAK_TPS = Number(__ENV.PEAK_TPS || 100);
const SPIKE_TPS = Number(__ENV.SPIKE_TPS || PEAK_TPS * 2);
const SCALE = Number(__ENV.TIME_SCALE || 1);
const CHAOS_LATENCY_MS = Number(__ENV.CHAOS_LATENCY_MS || 2000);
const RETRY_RATE = Number(__ENV.RETRY_RATE || 0.01);    // clientes que reenviam a mesma requisição

// Linha do tempo em segundos (antes da escala). As fases do replay saem daqui.
const T = {
  rampUp: 180, peakStart: 240, chaosStart: 270, chaosEnd: 360,
  peakEnd: 480, rampDownEnd: 540, spikeStart: 600, spikeEnd: 650, end: 720
};
const s = (sec) => Math.max(1, Math.round(sec * SCALE));
const dur = (sec) => `${s(sec)}s`;

const cards = new SharedArray("cards", () =>
  open("./data/cards.csv").split(/\r?\n/).slice(1).filter(l => l.startsWith("tok_")).map(l => l.split(",")[0]));

const MCCS = ["5411", "5812", "5541", "5912", "5732", "4111", "5999", "5814"];

const replays = new Counter("orbit_idempotent_replays");
const replayMismatches = new Counter("orbit_idempotency_mismatches");

export const options = {
  discardResponseBodies: false,
  scenarios: {
    steady: {
      executor: "constant-arrival-rate", exec: "authorize",
      rate: STEADY_TPS, timeUnit: "1s", duration: dur(T.end),
      preAllocatedVUs: 10, maxVUs: 50
    },
    peak: {
      executor: "ramping-arrival-rate", exec: "authorize", startTime: dur(T.rampUp),
      startRate: 0, timeUnit: "1s",
      // Folga de VUs: com a rede lenta cada pedido pode levar ~1 s, e sem VUs livres o k6
      // descarta iterações e mede menos carga do que a planejada
      preAllocatedVUs: Math.max(20, PEAK_TPS * 2), maxVUs: Math.max(60, PEAK_TPS * 8),
      stages: [
        { target: PEAK_TPS, duration: dur(T.peakStart - T.rampUp) },
        { target: PEAK_TPS, duration: dur(T.peakEnd - T.peakStart) },
        { target: 0, duration: dur(T.rampDownEnd - T.peakEnd) }
      ]
    },
    spike: {
      executor: "ramping-arrival-rate", exec: "authorize", startTime: dur(T.spikeStart),
      startRate: 0, timeUnit: "1s",
      preAllocatedVUs: Math.max(20, SPIKE_TPS), maxVUs: Math.max(60, SPIKE_TPS * 4),
      stages: [
        { target: SPIKE_TPS, duration: dur(10) },
        { target: SPIKE_TPS, duration: dur(T.spikeEnd - T.spikeStart - 20) },
        { target: 0, duration: dur(10) }
      ]
    },
    chaos: {
      executor: "per-vu-iterations", exec: "chaos", startTime: dur(T.chaosStart),
      vus: 1, iterations: 1, maxDuration: dur(T.chaosEnd - T.chaosStart + 60)
    }
  },
  thresholds: {
    // Erros HTTP (recusas de negócio são 200 com status DECLINED e não contam aqui)
    "http_req_failed{scenario:steady}": ["rate<0.01"],
    "http_req_failed{scenario:peak}": ["rate<0.01"],
    // Pico fora do caos: o orçamento do Polly é 800 ms; acima disso o problema não é a rede
    "http_req_duration{scenario:peak,phase:normal}": ["p(99)<1000"],
    // Caos: até o circuito abrir, cada pedido gasta o orçamento do Polly (~0,8 s) e enfileira um pouco.
    // Em 3 s pega a regressão da conexão presa durante a chamada (ADR-0012), que levou o p99 a 6 s.
    "http_req_duration{scenario:peak,phase:chaos}": ["p(99)<3000"],
    "orbit_idempotency_mismatches": ["count==0"],
    "checks": ["rate>0.99"]
  }
};

function setFaults(latencyMs) {
  const res = http.post(`${SIM_URL}/admin/faults`, JSON.stringify({ latencyMs, errorRate: 0 }),
    { headers: { "Content-Type": "application/json" }, tags: { name: "admin/faults" } });
  check(res, { "simulador aceitou a falha": r => r.status === 200 });
}

export function setup() {
  if (cards.length === 0) throw new Error("load-tests/data/cards.csv vazio ou ausente.");
  setFaults(40);   // começa sempre com a rede normal
}

function amount() {
  const r = Math.random();
  const [min, max] = r < 0.70 ? [5, 49.99] : r < 0.95 ? [50, 200] : [200, 1500];
  return Math.round((min + Math.random() * (max - min)) * 100) / 100;
}

// Fase pelo relógio do teste: caos da injeção da falha até 30 s depois de a rede voltar (tempo do circuito
// fechar). Os thresholds de latência do pico separam as duas fases.
function phaseNow() {
  const elapsed = exec.instance.currentTestRunDuration / 1000;
  return elapsed >= s(T.chaosStart) && elapsed < s(T.chaosEnd + 30) ? "chaos" : "normal";
}

export function authorize() {
  const body = JSON.stringify({
    cardToken: cards[Math.floor(Math.random() * cards.length)],
    amount: amount(),
    currency: "EUR",
    merchantId: `mer_${String(1 + Math.floor(Math.random() * 50000)).padStart(6, "0")}`,
    mcc: MCCS[Math.floor(Math.random() * MCCS.length)]
  });
  const params = {
    headers: {
      "Content-Type": "application/json",
      "Idempotency-Key": `k6-${exec.scenario.name}-${exec.vu.idInTest}-${exec.vu.iterationInScenario}-${Date.now()}`
    },
    tags: { name: "POST /v1/authorizations", phase: phaseNow() }
  };

  const res = http.post(`${BASE_URL}/v1/authorizations`, body, params);
  const ok = check(res, {
    "status 200": r => r.status === 200,
    "decisão válida": r => r.status === 200 && ["APPROVED", "DECLINED"].includes(r.json("status"))
  });

  // Uma parte dos clientes reenvia a mesma requisição: deve voltar a mesma autorização, sem nova cobrança
  if (ok && Math.random() < RETRY_RATE) {
    const again = http.post(`${BASE_URL}/v1/authorizations`, body, params);
    replays.add(1);
    if (again.status !== 200 || again.json("authorizationId") !== res.json("authorizationId"))
      replayMismatches.add(1);
  }
}

export function chaos() {
  setFaults(CHAOS_LATENCY_MS);
  sleep(s(T.chaosEnd - T.chaosStart));
  setFaults(40);
}

export function teardown() {
  setFaults(40);
}

// Fases e eventos com horário real, no formato do --script do run-exporter
function runScript(start) {
  const at = sec => new Date(start.getTime() + Math.round(sec * SCALE) * 1000).toISOString();
  const phase = (from, to, kind, pt, en) => ({ from: at(from), to: at(to), kind, label: { pt, en } });
  return {
    phases: [
      phase(0, T.rampUp, "steady", "Tráfego médio", "Average traffic"),
      phase(T.rampUp, T.peakStart, "ramp", "Rampa", "Ramp up"),
      phase(T.peakStart, T.chaosStart, "peak", `Pico ${PEAK_TPS} TPS`, `Peak ${PEAK_TPS} TPS`),
      phase(T.chaosStart, T.chaosEnd, "chaos", "Caos: rede lenta no pico", "Chaos: slow network at peak"),
      phase(T.chaosEnd, T.peakEnd, "peak", "Pico, rede recuperada", "Peak, network back"),
      phase(T.peakEnd, T.rampDownEnd, "ramp", "Descida", "Ramp down"),
      phase(T.rampDownEnd, T.spikeStart, "steady", "Recuperação", "Recovery"),
      phase(T.spikeStart, T.spikeEnd, "peak", `Spike ${SPIKE_TPS} TPS`, `Spike ${SPIKE_TPS} TPS`),
      phase(T.spikeEnd, T.end, "steady", "Drenagem", "Drain")
    ],
    events: [
      { at: at(T.chaosStart), type: "chaos",
        title: { pt: `Rede de cartões com ${CHAOS_LATENCY_MS / 1000} s de latência`, en: `Card network with ${CHAOS_LATENCY_MS / 1000} s latency` },
        detail: { pt: "Falha injetada no simulador durante o pico.", en: "Fault injected in the simulator during the peak." } },
      { at: at(T.chaosEnd), type: "phase",
        title: { pt: "Rede de cartões normalizada", en: "Card network back to normal" },
        detail: { pt: "Latência do simulador volta a 40 ms.", en: "Simulator latency back to 40 ms." } },
      { at: at(T.spikeStart), type: "phase",
        title: { pt: `Spike de ${SPIKE_TPS} TPS`, en: `${SPIKE_TPS} TPS spike` },
        detail: { pt: "Rajada curta acima do pico.", en: "Short burst above the peak." } }
    ],
    summary: { transactions: null, duplicateCharges: null, discrepancies: null, negativeBalances: null, costEur: null }
  };
}

export function handleSummary(data) {
  const end = new Date();
  const start = new Date(end.getTime() - data.state.testRunDurationMs);
  const margin = 60 * 1000;
  const from = new Date(start.getTime() - margin).toISOString().replace(/\.\d+Z$/, "Z");
  const to = new Date(end.getTime() + margin).toISOString().replace(/\.\d+Z$/, "Z");
  const runId = `run-${start.toISOString().slice(0, 16).replace(/[-:]/g, "").replace("T", "-")}`;

  const next = [
    "",
    `Janela do teste (UTC): ${start.toISOString()} → ${end.toISOString()}`,
    "Próximos passos (espere as três filas do painel \"Filas\" zerarem no Grafana):",
    "  1. Lançamentos no extrato (connection string em: painel do Aspire → statements → ConnectionStrings__cosmos):",
    `     dotnet run --project src/services/statements --no-build -- count --from ${from} --to ${to} --connection "COSMOS_CONNECTION"`,
    "  2. Reconciliação (NOME = container do SQL: docker ps --format \"{{.Names}}\" | findstr sql; N = statements do passo 1):",
    `     docker exec -i NOME bash -c "/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P \\"$MSSQL_SA_PASSWORD\\" ` +
      `-d orbitdb -C -I -h -1 -W -v FROM=${from} TO=${to} COSMOS=N -i /dev/stdin" < load-tests/sql/reconcile.sql`,
    "     e copie o JSON (sem o detail) para \"summary\" em load-tests/results/run-script.json",
    `  3. Exportação: dotnet run --project tools/run-exporter -- --from ${from} --to ${to} ` +
      `--run-id ${runId} --script load-tests/results/run-script.json --out frontend/replay/run.json`,
    ""
  ].join("\n");

  return {
    stdout: textSummary(data, { indent: " ", enableColors: true }) + "\n" + next,
    "load-tests/results/k6-summary.json": JSON.stringify(data, null, 2),
    "load-tests/results/run-script.json": JSON.stringify(runScript(start), null, 2)
  };
}
