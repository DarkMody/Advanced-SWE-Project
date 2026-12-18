// PayLink load test: 100 payments per second sustained for 1 minute against the mock billers (section 3.4).
//
//   docker compose --profile perf run --rm k6
//
// What it does
//   setup():    registers CUSTOMERS customers and tops up each wallet, and resets ElectroCo to its normal behaviour.
//   scenario:   constant arrival rate of RATE payments per second for DURATION. Every payment is a real
//               POST /api/v1/payments (fraud checks, wallet hold, ElectroCo call, final charge, event to Redis).
//               Every 50th payment is sent a second time with the same Idempotency-Key (must return the same payment).
//   teardown(): reads every wallet back: no negative balance, nothing left on hold, every charge a whole number of
//               payments (5.00 + 2.50 fee each), i.e. no double charge.
//
// Customers are used round-robin, so with 1500 customers each one pays 4 times per minute and never reaches the
// velocity rule (more than 5 payments in 60 seconds is blocked).

import http from 'k6/http';
import exec from 'k6/execution';
import { check } from 'k6';
import { Rate, Counter } from 'k6/metrics';

const BASE = __ENV.BASE_URL || 'http://localhost:8080';
const ELECTROCO_ADMIN = __ENV.ELECTROCO_ADMIN_URL || 'http://localhost:8081';
const RATE = parseInt(__ENV.RATE || '100', 10);
const DURATION = __ENV.DURATION || '1m';
const CUSTOMERS = parseInt(__ENV.CUSTOMERS || '1500', 10);

const SERVICE_ELECTRICITY = '33333333-3333-3333-3333-333333333301';
const AMOUNT = 5;          // the minimum single payment
const FEE = 2.5;           // fixed fee for electricity
const TOP_UP = 100;
const JSON_HEADERS = { 'Content-Type': 'application/json' };

const paymentsCompleted = new Rate('payments_completed');
const duplicatesReturnedSame = new Rate('duplicates_return_original');
const walletsChecked = new Counter('wallets_checked');
const negativeBalances = new Counter('negative_balances');
const doubleCharges = new Counter('double_charges');
const stuckHolds = new Counter('stuck_holds');
const missingCharges = new Counter('missing_charges');

export const options = {
  setupTimeout: '10m',
  teardownTimeout: '5m',
  scenarios: {
    payments: {
      executor: 'constant-arrival-rate',
      rate: RATE,
      timeUnit: '1s',
      duration: DURATION,
      preAllocatedVUs: 150,
      maxVUs: 600,
    },
  },
  thresholds: {
    // Performance target: the rate is reached (nothing dropped) and answers stay fast.
    dropped_iterations: ['count==0'],
    'http_req_duration{name:pay}': ['p(95)<1500', 'p(99)<3000'],
    'http_req_failed{name:pay}': ['rate<0.01'],
    // Correctness target: zero double charges and zero negative balances.
    payments_completed: ['rate>0.99'],
    duplicates_return_original: ['rate==1'],
    negative_balances: ['count==0'],
    double_charges: ['count==0'],
    stuck_holds: ['count==0'],
    missing_charges: ['count==0'],
  },
};

function durationSeconds(value) {
  const match = /^(\d+)(ms|s|m|h)$/.exec(String(value).trim());
  if (!match) throw new Error(`Unsupported DURATION '${value}'. Use a value such as 60s or 1m.`);
  const amount = Number(match[1]);
  switch (match[2]) {
    case 'ms': return amount / 1000;
    case 's': return amount;
    case 'm': return amount * 60;
    case 'h': return amount * 3600;
    default: throw new Error(`Unsupported DURATION '${value}'.`);
  }
}

function batches(items, size) {
  const out = [];
  for (let i = 0; i < items.length; i += size) out.push(items.slice(i, i + size));
  return out;
}

export function setup() {
  // Start from a known ElectroCo: normal mode, 200 ms.
  http.post(`${ELECTROCO_ADMIN}/admin/config`, JSON.stringify({ mode: 'Normal', delayMs: 200 }), { headers: JSON_HEADERS, tags: { name: 'setup' } });

  const runSalt = Date.now() % 40000000;
  const customers = [];
  for (const chunk of batches([...Array(CUSTOMERS).keys()], 50)) {
    const registrations = chunk.map((i) => ({
      method: 'POST',
      url: `${BASE}/api/v1/accounts/register`,
      body: JSON.stringify({ fullName: `Load Test ${i}`, phoneNumber: `010${10000000 + runSalt + i}`, password: 'StrongPassword1' }),
      params: { headers: JSON_HEADERS, tags: { name: 'setup' } },
    }));
    const registered = http.batch(registrations);
    const created = registered.map((r) => (r.status === 201 ? r.json() : null)).filter((p) => p !== null);

    const topUps = created.map((p) => ({
      method: 'POST',
      url: `${BASE}/api/v1/accounts/${p.accountId}/wallet/topups/card`,
      body: JSON.stringify({ amount: TOP_UP, cardNumber: '4111111111114242' }),
      params: { headers: { ...JSON_HEADERS, 'X-User-Id': p.userId }, tags: { name: 'setup' } },
    }));
    http.batch(topUps);
    for (const p of created) customers.push({ accountId: p.accountId, userId: p.userId });
  }

  if (customers.length < CUSTOMERS) {
    throw new Error(`Only ${customers.length} of ${CUSTOMERS} customers could be created; check the API.`);
  }
  // constant-arrival-rate assigns global iteration indexes round-robin to customer wallets.
  // Record the planned unique payment count per wallet so teardown can detect an extra full charge,
  // not merely a spend that happens to be a multiple of the bill + fee.
  const plannedIterations = Math.ceil(RATE * durationSeconds(DURATION));
  const expectedPaymentsByCustomer = Array(CUSTOMERS).fill(0);
  for (let i = 0; i < plannedIterations; i++) expectedPaymentsByCustomer[i % CUSTOMERS]++;

  return { customers, expectedPaymentsByCustomer, runId: `${Date.now()}` };
}

function payRequest(customer, key) {
  return http.post(
    `${BASE}/api/v1/payments`,
    JSON.stringify({ customerAccountId: customer.accountId, serviceId: SERVICE_ELECTRICITY, amount: AMOUNT, fields: { meter_number: '12345678' } }),
    { headers: { ...JSON_HEADERS, 'X-User-Id': customer.userId, 'Idempotency-Key': key }, tags: { name: 'pay' } },
  );
}

export default function (data) {
  const n = exec.scenario.iterationInTest;
  const customer = data.customers[n % data.customers.length];
  const key = `perf-${data.runId}-${n}`;

  const response = payRequest(customer, key);
  const completed = response.status === 200 && response.json('state') === 'Completed';
  paymentsCompleted.add(completed);
  check(response, { 'payment answered 200 Completed': () => completed });

  // Hard case 1 under load: the same request again returns the first payment, not a second one.
  if (n % 50 === 0) {
    if (!completed) {
      // A duplicate replay is only meaningful after a completed first request; count a failed first
      // request as a failed sample rather than silently excluding it from the threshold.
      duplicatesReturnedSame.add(false);
    } else {
      const again = payRequest(customer, key);
      duplicatesReturnedSame.add(again.status === 200 && again.json('paymentReference') === response.json('paymentReference'));
    }
  }
}

export function teardown(data) {
  const unit = AMOUNT + FEE;
  for (const [chunkIndex, chunk] of batches(data.customers, 50).entries()) {
    const wallets = http.batch(chunk.map((c) => ({
      method: 'GET',
      url: `${BASE}/api/v1/accounts/${c.accountId}/wallet`,
      params: { headers: { 'X-User-Id': c.userId }, tags: { name: 'verify' } },
    })));
    for (const [offset, w] of wallets.entries()) {
      if (w.status !== 200) continue;
      walletsChecked.add(1);
      const available = Number(w.json('availableBalance'));
      const held = Number(w.json('heldBalance'));
      if (available < 0) negativeBalances.add(1);
      if (held !== 0) stuckHolds.add(1);
      // Compare the final spend to this wallet's exact planned payment count. A double charge can
      // still be a clean multiple of 7.50, so testing divisibility alone is insufficient.
      const spent = Math.round((TOP_UP - available) * 100) / 100;
      const customerIndex = chunkIndex * 50 + offset;
      const expectedSpent = data.expectedPaymentsByCustomer[customerIndex] * unit;
      if (spent > expectedSpent + 0.01) doubleCharges.add(1);
      if (spent < expectedSpent - 0.01) missingCharges.add(1);
      const payments = spent / unit;
      if (!Number.isInteger(Math.round(payments * 100) / 100) || spent < 0) doubleCharges.add(1);
    }
  }
}

export function handleSummary(data) {
  const m = data.metrics;
  const get = (name, stat) => (m[name] && m[name].values && m[name].values[stat] !== undefined ? m[name].values[stat] : NaN);
  const pay = (stat) => get('http_req_duration{name:pay}', stat);
  const lines = [
    '',
    '=== PayLink load test result ===',
    `payments sent:        ${get('iterations', 'count')} at ${get('iterations', 'rate').toFixed(1)} per second (target ${RATE})`,
    `dropped iterations:   ${get('dropped_iterations', 'count') || 0}`,
    `completed:            ${(get('payments_completed', 'rate') * 100).toFixed(2)} %`,
    `pay latency:          p50 ${pay('med').toFixed(0)} ms, p95 ${pay('p(95)').toFixed(0)} ms, p99 ${pay('p(99)').toFixed(0)} ms, max ${pay('max').toFixed(0)} ms`,
    `wallets verified:     ${get('wallets_checked', 'count')} (negative: ${get('negative_balances', 'count') || 0}, double charges: ${get('double_charges', 'count') || 0}, missing charges: ${get('missing_charges', 'count') || 0}, stuck holds: ${get('stuck_holds', 'count') || 0})`,
    '',
  ];
  return {
    stdout: lines.join('\n'),
    '/perf/results/summary.json': JSON.stringify(data, null, 2),
  };
}
