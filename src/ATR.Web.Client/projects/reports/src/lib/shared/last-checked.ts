import { DatePipe } from '@angular/common';
import { Component, computed, input } from '@angular/core';
import { relativeTime } from '@dagnodes/atr-web-platform';

/**
 * "last checked 5 min ago", the absolute local time on hover; amber when the report is stale. A report without
 * a capture was never checked; one whose capture lost its record of the time says so.
 */
@Component({
  selector: 'app-last-checked',
  imports: [DatePipe],
  template: `@if (at(); as at) {
      <span
        [class]="stale() ? 'text-amber-700 font-medium' : 'text-slate-500'"
        [title]="at | date: 'medium'"
      >
        last checked {{ relative() }}
        @if (stale()) {
          (stale)
        }
      </span>
    } @else if (captured()) {
      <span class="text-slate-500">checked, time unknown</span>
    } @else {
      <span class="text-slate-500">never checked</span>
    }`,
})
export class LastChecked {
  readonly at = input<string | null | undefined>();
  readonly stale = input(false);
  /** True when the report has a capture, its `snapshotId`. */
  readonly captured = input(false);
  /** Milliseconds since the epoch, from the page's clock. */
  readonly now = input.required<number>();
  protected readonly relative = computed(() => {
    const at = this.at();
    return at ? relativeTime(at, this.now()) : '';
  });
}
