import { Component, inject, signal } from '@angular/core';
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
    @if (signOutFailed()) {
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

  /**
   * Set while the last sign-out's answer did not confirm it. The service expires the cookie before it writes its
   * answer, so after an answer that cannot be read, or none, the session is ended or it is not; a refusal leaves it
   * open. One line is true of each, and the header shows neither an open session as ended nor an ended one as open.
   */
  protected readonly signOutFailed = signal(false);

  /** True while a sign-out waits for its answer; the button is disabled for that time. */
  protected readonly signingOut = toSignal(inject(SessionState).leaving, { requireSync: true });

  /** Asks the service to expire the cookie and opens the key page once it has. One sign-out runs at a time. */
  protected signOut(): void {
    if (this.signingOut()) {
      return;
    }
    this.session.signOut().subscribe({
      next: () => {
        this.signOutFailed.set(false);
        void this.router.navigateByUrl(this.signIn);
      },
      error: () => this.signOutFailed.set(true),
    });
  }
}
