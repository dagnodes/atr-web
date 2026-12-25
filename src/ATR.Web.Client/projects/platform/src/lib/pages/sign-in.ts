import { DOCUMENT } from '@angular/common';
import { Component, inject, input, signal } from '@angular/core';
import { Router } from '@angular/router';
import { ApiError, INVALID_ANSWER, isInvalidAnswer } from '../core/api-error';
import { PLATFORM_ROUTES, PLATFORM_TEXTS } from '../core/configuration';
import { ERROR_CODES, ERROR_META_KEYS } from '../core/error-codes';
import { SessionApi, SessionState, returnPath, signInAddress } from '../core/session-api';

/**
 * The key page, at `PLATFORM_ROUTES.signIn`: the reader enters an API key once. The page posts it, clears the field,
 * and does not keep a copy: the service's answer is the session cookie. `returnUrl` is the address a 401 sent the
 * reader away from. `PLATFORM_TEXTS` says why the key is needed and where the reader's key was written.
 */
@Component({
  selector: 'app-sign-in',
  template: `
    <h2 class="text-lg font-semibold text-slate-900">Sign in</h2>
    <p class="mt-2 max-w-prose text-sm text-slate-700">
      {{ texts.keyPurpose }}
      @if (texts.keyFile; as keyFile) {
        <code class="font-mono text-xs">{{ keyFile.writtenBy }}</code> wrote yours to
        <code class="font-mono text-xs">{{ keyFile.path }}</code>.
      }
    </p>
    <form class="mt-4 flex max-w-xl flex-wrap items-end gap-3" (submit)="submit($event, key)">
      <label class="grow text-sm font-medium text-slate-700" for="api-key">
        API key
        <input
          #key
          id="api-key"
          name="api-key"
          type="password"
          autocomplete="off"
          spellcheck="false"
          required
          class="mt-1 block w-full rounded border border-slate-300 px-3 py-2 font-mono text-sm"
        />
      </label>
      <button
        type="submit"
        class="rounded bg-sky-700 px-4 py-2 text-sm font-medium text-white disabled:opacity-50"
        [disabled]="busy()"
      >
        Sign in
      </button>
    </form>
    @if (error(); as error) {
      <p role="alert" class="mt-3 text-sm text-rose-700">{{ error }}</p>
    } @else if (state.cookieNotKept()) {
      <p role="alert" class="mt-3 max-w-prose text-sm text-rose-700">
        The service accepted the key, but this browser did not send the session cookie with the next
        request. A browser that blocks cookies for this site does not keep it: allow cookies for
        this address and sign in again. A script is not affected; it sends the key in
        <code class="font-mono text-xs">X-Api-Key</code>.
      </p>
    }
  `,
})
export class SignInPage {
  private readonly api = inject(SessionApi);
  private readonly router = inject(Router);
  private readonly page = inject(DOCUMENT).location;
  private readonly routes = inject(PLATFORM_ROUTES);
  protected readonly texts = inject(PLATFORM_TEXTS);
  protected readonly state = inject(SessionState);
  private readonly messages: Record<number, string> = {
    401: 'The service does not accept this key.',
    403: `The service refused this page as the origin of the request. Open ${this.texts.application} at the address the service is configured for.`,
    429: 'Too many keys were refused. No key is checked for up to a minute; then try again.',
  };
  readonly returnUrl = input<string>();
  protected readonly busy = signal(false);
  protected readonly error = signal<string | undefined>(undefined);

  protected submit(event: Event, field: HTMLInputElement): void {
    event.preventDefault();
    const apiKey = field.value.trim();
    // The field does not keep the key, whether or not the service accepts it.
    field.value = '';
    if (apiKey === '' || this.busy()) {
      return;
    }
    this.busy.set(true);
    this.error.set(undefined);
    this.api.signIn(apiKey).subscribe({
      next: () => void this.router.navigateByUrl(returnPath(this.returnUrl(), this.routes)),
      error: (error: unknown) => {
        this.busy.set(false);
        this.error.set(error instanceof ApiError ? this.explain(error) : String(error));
      },
    });
  }

  /**
   * A 403 for the host name says where the browser signs in, and a 429 for the key's request quota is not the 429
   * of refused keys; every other refusal has its line in `messages`. A 2xx that is no answer has the platform's line
   * for it, whatever message it carried: the page does not know whether the service made the session.
   */
  private explain(error: ApiError): string {
    if (isInvalidAnswer(error)) {
      return INVALID_ANSWER;
    }
    if (error.responseStatus?.errorCode === ERROR_CODES.quotaExceeded) {
      return 'The service accepts this key and is limiting its requests for the moment. Try again within a minute.';
    }
    if (error.responseStatus?.errorCode === ERROR_CODES.wrongSessionHost) {
      const address = signInAddress(
        error.responseStatus.meta?.[ERROR_META_KEYS.sessionHost],
        this.page,
      );
      return address
        ? `A browser signs in to this service at ${address}, not at this address. Open that address and enter the key there.`
        : (error.serviceMessage ?? this.messages[403]);
    }
    return this.messages[error.status] ?? error.message;
  }
}
