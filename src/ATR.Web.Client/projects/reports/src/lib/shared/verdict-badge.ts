import { Component, computed, input } from '@angular/core';
import { ownValue } from '@dagnodes/atr-web-platform';
import { AtrReportVerdict } from '../../api/models';

const LABELS: Record<AtrReportVerdict, string> = {
  Clean: 'Clean',
  Attention: 'Needs attention',
  Unreadable: 'Unreadable',
  UsageError: 'Usage error',
  Failed: 'Failed',
  NotCollected: 'Not collected',
  Malformed: 'Malformed',
};

const STYLES: Record<AtrReportVerdict, string> = {
  Clean: 'bg-emerald-100 text-emerald-800',
  Attention: 'bg-amber-100 text-amber-900',
  Unreadable: 'bg-rose-100 text-rose-800',
  UsageError: 'bg-rose-100 text-rose-800',
  Failed: 'bg-rose-100 text-rose-800',
  NotCollected: 'bg-slate-100 text-slate-700',
  Malformed: 'bg-violet-100 text-violet-800',
};

/** The style of a verdict outside `STYLES`: an outline in no verdict's colour, so it reads as none of them. */
const UNKNOWN_STYLE = 'border border-slate-400 bg-white text-slate-700';

/**
 * The verdict of one report as a coloured label. A token outside the two maps is shown as an unknown verdict with
 * the token, in a style of its own: the service can send a verdict this client was built before, and an empty badge
 * or another verdict's colour would say something the client does not know. Each map is read by own property, so
 * `constructor` and `__proto__` are unknown verdicts too.
 */
@Component({
  selector: 'app-verdict-badge',
  template: `<span class="inline-block rounded px-2 py-0.5 text-xs font-medium" [class]="style()">{{
    label()
  }}</span>`,
})
export class VerdictBadge {
  readonly verdict = input.required<AtrReportVerdict>();
  protected readonly label = computed(
    () => ownValue(LABELS, this.verdict()) ?? `Unknown verdict: ${this.verdict()}`,
  );
  protected readonly style = computed(() => ownValue(STYLES, this.verdict()) ?? UNKNOWN_STYLE);
}
