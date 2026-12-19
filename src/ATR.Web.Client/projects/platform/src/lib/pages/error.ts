import { Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PLATFORM_ROUTES, PLATFORM_TEXTS } from '../core/configuration';
import { ownValue } from '../shared/own';

/**
 * The platform's line for a status, where the application's texts have none. Status 0 is a request that did not
 * reach a server and also an answer whose stream failed after a part of it, so its line claims neither.
 */
const MESSAGES: Record<string, string> = {
  '0': 'No complete answer arrived from the service.',
  '404': 'There is no page at this address.',
  '500': 'The service failed while answering. The service log holds the details.',
};

/**
 * The error page, at `PLATFORM_ROUTES.error`: what failed, without any detail from the response. The code is a
 * segment of the address, which anyone can write, so each lookup reads an own property: the application's line, then
 * the platform's, then the general one.
 */
@Component({
  selector: 'app-error',
  imports: [RouterLink],
  template: `
    <h2 class="text-lg font-semibold text-slate-900">{{ title() }}</h2>
    <p class="mt-2 text-slate-700">{{ message() }}</p>
    <a [routerLink]="home" class="mt-4 inline-block text-sky-700 underline">{{ texts.homeLink }}</a>
  `,
})
export class ErrorPage {
  readonly code = input('404');
  protected readonly texts = inject(PLATFORM_TEXTS);
  protected readonly home = inject(PLATFORM_ROUTES).home;
  protected readonly title = computed(() =>
    this.code() === '0' ? 'No complete response' : `Error ${this.code()}`,
  );
  protected readonly message = computed(
    () =>
      ownValue(this.texts.errors, this.code()) ??
      ownValue(MESSAGES, this.code()) ??
      'The request failed. Reload the page to try again.',
  );
}
