import { Component } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { ErrorBoxes, SignOut } from '@dagnodes/atr-web-platform';

/** ATR Web Eye's shell: the platform's error boxes, the header with its sign-out, and the page the route opens. */
@Component({
  imports: [RouterOutlet, RouterLink, ErrorBoxes, SignOut],
  selector: 'app-root',
  templateUrl: './app.html',
})
export class App {}
