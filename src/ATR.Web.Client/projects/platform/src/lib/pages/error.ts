import { Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PLATFORM_ROUTES, PLATFORM_TEXTS } from '../core/configuration';

/** The platform's line for a status, where the application's texts have none. */
const MESSAGES: Record<string, string> = {
  '0': 'The service did not answer.',
  '404': 'There is no page at this address.',
  '500': 'The service failed while answering. The service log holds the details.',
};

/** The error page, at `PLATFORM_ROUTES.error`: what failed, without any detail from the response. */
@Component({
  selector: 'app-error',
  imports: [RouterLink],
  template: `
    <h2 class="text-lg font-semibold text-slate-900">{{ title() }}</h2>
    <p class="mt-2 text-slate-700">{{ message() }}</p>
    <a [routerLink]="home" class="mt-4 inline-block text-sky-700 underline">Back to the overview</a>
  `,
})
export class ErrorPage {
  readonly code = input('404');
  private readonly lines = inject(PLATFORM_TEXTS).errors;
  protected readonly home = inject(PLATFORM_ROUTES).home;
  protected readonly title = computed(() =>
    this.code() === '0' ? 'No response' : `Error ${this.code()}`,
  );
  protected readonly message = computed(
    () =>
      this.lines[this.code()] ??
      MESSAGES[this.code()] ??
      'The request failed. Reload the page to try again.',
  );
}
