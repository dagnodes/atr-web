import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';
import { SIGN_IN, SessionApi } from './core/session-api';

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

  /** Asks the service to expire the cookie, then opens the key page whether or not the request arrived. */
  protected signOut(): void {
    const leave = () => void this.router.navigateByUrl(SIGN_IN);
    this.session.signOut().subscribe({ next: leave, error: leave });
  }
}
