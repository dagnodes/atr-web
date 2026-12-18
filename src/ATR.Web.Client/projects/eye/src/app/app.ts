import { Component } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { SignOut } from '@dagnodes/atr-web-platform';

/** ATR Eye's shell: the header with the platform's sign-out, and the page the route opens. */
@Component({
  imports: [RouterOutlet, RouterLink, SignOut],
  selector: 'app-root',
  templateUrl: './app.html',
})
export class App {}
