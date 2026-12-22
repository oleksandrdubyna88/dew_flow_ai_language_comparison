// One request line in, one reply line out. All connections share this one scheduler (R25).
import type { Scheduler } from './scheduler.ts';
import { REPLY_DONE, parseRequest, replyError, replyReport, replyTime } from './wire.ts';

// Throws BadRequest for a line that is not a valid request (unspecified by R27;
// the connection layer drops that connection).
export function handleLine(scheduler: Scheduler, line: string, realMode: boolean): string {
  const request = parseRequest(line);
  switch (request.cmd) {
    case 'submit': {
      const error = scheduler.submit(request.submission);
      return error === null ? REPLY_DONE : replyError(error);
    }
    case 'tick':
      // R20: tick does not occur in real mode; it is answered with the time and changes nothing.
      if (realMode) scheduler.sync();
      else scheduler.tick(request.ms);
      return replyTime(scheduler.now);
    case 'cancel':
      return scheduler.cancel(request.dag) ? REPLY_DONE : replyError('unknown-dag');
    case 'report': {
      const dag = scheduler.find(request.dag);
      return dag === undefined ? replyError('unknown-dag') : replyReport(dag, scheduler.now);
    }
  }
}
