// The client's journey under load, checked against the service level objectives in docs/slo.md.
//
//   browse: at a steady rate, the transaction list, the dispute history and one dispute's timeline
//   retry:  the same lodging sent again with its Idempotency-Key, as a phone on a bad connection does; it must return
//           the original dispute every time, and no second one may be created
//
// Run with `make load`, against the stack's gateway. BASE_URL overrides the address; DURATION the length of the run.
import http from 'k6/http';
import { check, fail } from 'k6';
import { Counter } from 'k6/metrics';

const baseUrl = __ENV.BASE_URL || 'http://localhost:8080';
const duration = __ENV.DURATION || '60s';

const serverErrors = new Counter('server_errors');
const wrongReplays = new Counter('wrong_replays');

export const options = {
  scenarios: {
    browse: {
      executor: 'constant-arrival-rate',
      exec: 'browse',
      rate: 20,
      timeUnit: '1s',
      duration,
      preAllocatedVUs: 20,
      maxVUs: 60,
    },
    retry: {
      executor: 'constant-arrival-rate',
      exec: 'retryLodging',
      rate: 2,
      timeUnit: '1s',
      duration,
      preAllocatedVUs: 2,
      maxVUs: 10,
    },
  },
  // The objectives, as k6 thresholds: the run fails if any is missed.
  thresholds: {
    'http_req_duration{kind:read}': ['p(95)<300', 'p(99)<1000'],
    'http_req_duration{kind:lodge}': ['p(95)<500'],
    http_req_failed: ['rate<0.001'],
    server_errors: ['count==0'],
    wrong_replays: ['count==0'],
    checks: ['rate==1'],
  },
  summaryTrendStats: ['avg', 'p(50)', 'p(95)', 'p(99)', 'max'],
};

const json = { headers: { 'Content-Type': 'application/json' } };

function get(path) {
  const response = http.get(`${baseUrl}${path}`, { tags: { kind: 'read', name: path.replace(/[0-9a-f-]{36}/, '{id}') } });
  if (response.status >= 500) serverErrors.add(1);
  return response;
}

// Lodges one dispute on a transaction that can still be disputed, once, before the run. Its key and body are then
// replayed throughout.
export function setup() {
  const transactions = http.get(`${baseUrl}/api/v1/transactions`).json();
  const candidate = transactions.find((transaction) => transaction.canDispute && transaction.reasons.length > 0);
  if (!candidate) fail('No transaction left that can be disputed; reset the stack (make nuke && make up)');

  const body = JSON.stringify({
    transactionId: candidate.id,
    reason: candidate.reasons[0].code,
    description: 'Load test: lodged once, then retried.',
    amountMinor: null,
    hardship: false,
  });
  const key = `load-test-${Date.now()}`;
  const first = http.post(`${baseUrl}/api/v1/disputes`, body, { headers: { ...json.headers, 'Idempotency-Key': key } });
  if (first.status !== 201) fail(`The first lodging returned ${first.status}: ${first.body}`);

  return { body, key, reference: first.json('summary.reference') };
}

export function browse() {
  const transactions = get('/api/v1/transactions');
  const disputes = get('/api/v1/disputes');
  check(transactions, { 'transactions listed': (r) => r.status === 200 });
  check(disputes, { 'disputes listed': (r) => r.status === 200 });

  const history = disputes.status === 200 ? disputes.json() : [];
  if (history.length > 0) {
    const timeline = get(`/api/v1/disputes/${history[0].id}`);
    check(timeline, { 'dispute shown': (r) => r.status === 200 });
  }
}

export function retryLodging(lodged) {
  const response = http.post(`${baseUrl}/api/v1/disputes`, lodged.body, {
    headers: { ...json.headers, 'Idempotency-Key': lodged.key },
    tags: { kind: 'lodge', name: '/api/v1/disputes' },
  });
  if (response.status >= 500) serverErrors.add(1);
  const same = response.status === 201 && response.json('summary.reference') === lodged.reference;
  if (!same) wrongReplays.add(1);
  check(response, { 'retry returns the original dispute': () => same });
}

// After the run: still exactly one dispute for the transaction, however many retries arrived.
export function teardown(lodged) {
  const disputes = http.get(`${baseUrl}/api/v1/disputes`).json();
  const copies = disputes.filter((dispute) => dispute.reference === lodged.reference).length;
  check(copies, { 'one dispute, however many retries': (count) => count === 1 });
}
