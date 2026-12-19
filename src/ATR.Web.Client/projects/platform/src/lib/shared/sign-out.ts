import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router } from '@angular/router';
import { filter, map } from 'rxjs';
import { PLATFORM_ROUTES } from '../core/configuration';
import { SessionApi, SessionState } from '../core/session-api';

/**
 * The button that ends the browser's session, for an application's header. It asks the service to expire the cookie
 * and opens the key page once it has; the key page has no session to end, so the button is not shown there.
 */
@Component({
  selector: 'app-sign-out',
  template: `@if (!onSignIn()) {
    @if (state.signOutUnconfirmed()) {
      <span role="alert" class="mr-2 text-rose-700"
        >Sign-out could not be confirmed; the session may still be open.</span
      >
    }
    <button
      type="button"
      class="text-sky-700 underline disabled:text-slate-400"
      [disabled]="signingOut()"
      (click)="signOut()"
    >
      Sign out
    </button>
  }`,
})
export class SignOut {
  private readonly session = inject(SessionApi);
  private readonly router = inject(Router);
  private readonly signIn = inject(PLATFORM_ROUTES).signIn;

  protected readonly onSignIn = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map(() => this.router.url.startsWith(this.signIn)),
    ),
    { initialValue: false },
  );

  /** `signOutUnconfirmed` is the line's condition: one line is true of every way a sign-out fails. */
  protected readonly state = inject(SessionState);

  /** True while a sign-out waits for its answer; the button is disabled for that time. */
  protected readonly signingOut = toSignal(this.state.leaving, { requireSync: true });

  /** Asks the service to expire the cookie and opens the key page once it has. One sign-out runs at a time. */
  protected signOut(): void {
    if (this.signingOut()) {
      return;
    }
    this.session.signOut().subscribe({
      next: () => void this.router.navigateByUrl(this.signIn),
      // `SessionApi.signOut` records the failure, which the template shows.
      error: () => undefined,
    });
  }
}
