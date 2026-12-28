import http from 'k6/http';
import { check, sleep } from 'k6';
import { Rate } from 'k6/metrics';

const correct = new Rate('correct_page');
export const options = {
    vus: 5,
    duration: '30s',
    thresholds: {
        http_req_failed: ['rate==0'],
        correct_page: ['rate==1'],
        http_req_duration: ['p(95)<500'],
    },
};
if (!__ENV.TASK_TOKEN) throw new Error('Set TASK_TOKEN with scripts/Login.cs');
const port = Number(__ENV.API_PORT || '18083');
const url = 'http://127.0.0.1:' + port + '/api/v1/organizations/30000000-0000-4000-8000-000000000001' +
    '/projects/40000000-0000-4000-8000-000000000001/tasks?state=InProgress&pageSize=25';
export default function () {
    const response = http.get(url, { headers: { Authorization: 'Bearer ' + __ENV.TASK_TOKEN } });
    correct.add(check(response, {
        'authenticated filtered page': r => r.status === 200 && r.json('items').length === 25 &&
            r.json('items').every(t => t.state === 'InProgress') && !!r.headers['X-Trace-Id'],
    }));
    sleep(0.05);
}
