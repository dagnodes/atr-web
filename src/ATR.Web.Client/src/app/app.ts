import { Component, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';
import { SIGN_IN, SessionApi, SessionState } from './core/session-api';

@Component({
  imports: [RouterOutlet, RouterLink],
  selector: 'app-root',
  templateUrl: './app.html',
})
export class App {
  private readonly session = inject(SessionApi);
  private readonly router = inject(Router);

  /** The key page has no session to end, so it does not offer to end one. */
  protected readonly onSignIn = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map(() => this.router.url.startsWith(SIGN_IN)),
    ),
    { initialValue: false },
  );

  /** Set while the last sign-out was not answered, so the header does not show an open session as ended. */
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
        void this.router.navigateByUrl(SIGN_IN);
      },
      error: () => this.signOutFailed.set(true),
    });
  }
}
