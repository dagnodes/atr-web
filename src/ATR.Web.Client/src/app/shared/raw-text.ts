import { Component, input } from '@angular/core';
import { AtrRawText } from '../../api/models';

/** A byte field: its text, and a "non-UTF-8" marker whose tooltip holds the exact bytes in base64. */
@Component({
  selector: 'app-raw-text',
  template: `<span class="break-all font-mono">{{ value().text }}</span>
    @if (value().rawBase64; as raw) {
      <span
        class="ml-1 rounded bg-slate-200 px-1 text-[10px] uppercase text-slate-700"
        [title]="'base64: ' + raw"
        >non-UTF-8</span
      >
    }`,
})
export class RawText {
  readonly value = input.required<AtrRawText>();
}
