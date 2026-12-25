import { DatePipe } from '@angular/common';
import { Component, inject } from '@angular/core';
import { ErrorList } from '../core/error-list';

/**
 * The errors of `ErrorList` as boxes, the latest on top, each with a button that closes it. An application places it
 * ahead of its header; it stays at the top of the window while the page scrolls, and scrolls by itself when the boxes
 * take more than half the window.
 */
@Component({
  selector: 'app-error-boxes',
  imports: [DatePipe],
  host: { class: 'sticky top-0 z-10 block max-h-[50vh] overflow-y-auto' },
  template: `
    @for (error of list.errors(); track error.id) {
      <section
        role="alert"
        class="mx-auto my-2 flex max-w-6xl items-start gap-3 rounded border border-rose-300 bg-rose-50 px-4 py-3 text-sm text-rose-900 shadow"
      >
        <div class="min-w-0 grow">
          <h2 class="font-semibold">
            {{ error.source === 'server' ? 'Server error' : 'Client error' }}: {{ error.title }}
            @if (error.count > 1) {
              <span class="font-normal">({{ error.count }} times)</span>
            }
          </h2>
          @if (error.fields.length > 0) {
            <ul class="mt-1">
              @for (field of error.fields; track $index) {
                <li class="break-words">
                  <code class="font-mono text-xs">{{ field.name }}</code> {{ field.message }}
                </li>
              }
            </ul>
          } @else {
            <p class="mt-1 break-words">{{ error.message }}</p>
          }
          <p class="mt-1 font-mono text-xs break-all text-rose-700">
            {{ error.at | date: 'mediumTime' }}
            @if (error.request) {
              · {{ error.request }}
            }
            @if (error.traceId) {
              · trace {{ error.traceId }}
            }
          </p>
          @if (error.stackTrace) {
            <details class="mt-1">
              <summary class="cursor-pointer text-xs">Stack trace</summary>
              <pre class="mt-1 font-mono text-xs break-all whitespace-pre-wrap">{{
                error.stackTrace
              }}</pre>
            </details>
          }
        </div>
        <button
          type="button"
          class="rounded border border-rose-300 px-2 py-0.5 text-xs hover:bg-rose-100"
          [attr.aria-label]="'Close the error ' + error.title"
          (click)="list.close(error.id)"
        >
          Close
        </button>
      </section>
    }
  `,
})
export class ErrorBoxes {
  protected readonly list = inject(ErrorList);
}
