// DAG job scheduler over TCP. PORT is the port, SLOTS the concurrency limit (default 1),
// CLOCK is `virtual` (default) or `real`. SIGTERM cancels everything, writes one report
// line per DAG to standard output, and exits 0.
import { WakeUp, makeMonotonicReader } from './clock.ts';
import { Scheduler } from './scheduler.ts';
import { closeAll, createHub } from './server.ts';
import type { Hub } from './server.ts';
import { reportObject } from './wire.ts';

const EXIT_GUARD_MS = 4000; // R6: exit within 5 seconds even if standard output stalls

function readSlots(): number {
  const raw = process.env.SLOTS;
  const slots = raw === undefined || raw === '' ? 1 : Number.parseInt(raw, 10);
  return Number.isInteger(slots) && slots >= 1 ? slots : 1;
}

function writeChunk(text: string): Promise<void> {
  return new Promise((resolve) => {
    process.stdout.write(text, () => resolve());
  });
}

// R7: the report line of every DAG, in the order of submission, each fully written before the next.
async function stopAndReport(hub: Hub, scheduler: Scheduler, wake: WakeUp | null): Promise<void> {
  wake?.cancel();
  closeAll(hub);
  const dags = scheduler.stop();
  for (const dag of dags) await writeChunk(`${reportObject(dag, scheduler.now)}\n`);
}

function main(): void {
  const realMode = process.env.CLOCK === 'real';
  const reader = realMode ? makeMonotonicReader() : null;
  const scheduler = new Scheduler(readSlots(), reader);
  const wake = reader === null ? null : new WakeUp(scheduler, reader);
  const hub = createHub(scheduler, realMode, () => wake?.arm());

  let stopping = false;
  const onTerm = (): void => {
    if (stopping) return;
    stopping = true;
    setTimeout(() => process.exit(0), EXIT_GUARD_MS);
    stopAndReport(hub, scheduler, wake)
      .catch((err: unknown) => console.error('stop failed:', err))
      .finally(() => process.exit(0));
  };
  process.on('SIGTERM', onTerm);
  process.on('SIGINT', onTerm);
  // A fault in one request must not end the daemon (R5).
  process.on('uncaughtException', (err) => console.error('uncaught:', err));
  process.stdout.on('error', () => process.exit(0));

  hub.server.listen({ port: Number(process.env.PORT), host: '127.0.0.1' });
}

main();
