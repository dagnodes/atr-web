import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, ErrorHandler, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import {
  ListingErrorHandler,
  PLATFORM_TEXTS,
  PlatformTexts,
  errorInterceptor,
} from '@dagnodes/atr-web-platform';
import { routes } from './app.routes';

/** What the platform's pages say of ATR Web Eye: its name, its key, its unit and the snapshot it reads. */
const TEXTS: PlatformTexts = {
  application: 'ATR Web Eye',
  keyPurpose: "The reports describe this host's security state, so reading them needs an API key.",
  keyFile: { writtenBy: 'install.sh', path: '~/.config/atr-web/eye/api-key' },
  errors: {
    '0': 'No complete answer arrived from the service. Check that atr-web-eye is running.',
    '503':
      'The report snapshot could not be read. Check atr-web-collector.timer and the snapshot directory.',
  },
  homeLink: 'Back to the overview',
};

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    { provide: ErrorHandler, useClass: ListingErrorHandler },
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(withInterceptors([errorInterceptor])),
    { provide: PLATFORM_TEXTS, useValue: TEXTS },
  ],
};
