import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';

const MESSAGES: Record<string, string> = {
  '0': 'The service did not answer. Check that atr-web-eye is running.',
  '404': 'There is no page at this address.',
  '500': 'The service failed while answering. The service log holds the details.',
  '503':
    'The report snapshot could not be read. Check the snapshot timer and the snapshot directory.',
};

/** `/error/:code`: what failed, without any detail from the response. */
@Component({
  selector: 'app-error',
  imports: [RouterLink],
  template: `
    <h2 class="text-lg font-semibold text-slate-900">{{ title() }}</h2>
    <p class="mt-2 text-slate-700">{{ message() }}</p>
    <a routerLink="/" class="mt-4 inline-block text-sky-700 underline">Back to the overview</a>
  `,
})
export class ErrorPage {
  readonly code = input('404');
  protected readonly title = computed(() =>
    this.code() === '0' ? 'No response' : `Error ${this.code()}`,
  );
  protected readonly message = computed(
    () => MESSAGES[this.code()] ?? 'The request failed. Reload the page to try again.',
  );
}
