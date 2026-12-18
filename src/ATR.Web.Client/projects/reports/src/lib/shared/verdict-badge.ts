import { Component, computed, input } from '@angular/core';
import { AtrReportVerdict } from '../../api/models';

const LABELS: Record<AtrReportVerdict, string> = {
  clean: 'Clean',
  attention: 'Needs attention',
  unreadable: 'Unreadable',
  usageError: 'Usage error',
  failed: 'Failed',
  notCollected: 'Not collected',
  malformed: 'Malformed',
};

const STYLES: Record<AtrReportVerdict, string> = {
  clean: 'bg-emerald-100 text-emerald-800',
  attention: 'bg-amber-100 text-amber-900',
  unreadable: 'bg-rose-100 text-rose-800',
  usageError: 'bg-rose-100 text-rose-800',
  failed: 'bg-rose-100 text-rose-800',
  notCollected: 'bg-slate-100 text-slate-700',
  malformed: 'bg-violet-100 text-violet-800',
};

/** The verdict of one report as a coloured label. */
@Component({
  selector: 'app-verdict-badge',
  template: `<span class="inline-block rounded px-2 py-0.5 text-xs font-medium" [class]="style()">{{
    label()
  }}</span>`,
})
export class VerdictBadge {
  readonly verdict = input.required<AtrReportVerdict>();
  protected readonly label = computed(() => LABELS[this.verdict()]);
  protected readonly style = computed(() => STYLES[this.verdict()]);
}
