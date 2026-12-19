import { InjectionToken } from '@angular/core';

/**
 * The address the API's paths (`/api/session`, `/api/reports/…`) are resolved against: empty for the page's own
 * origin. Every client of the workspace reads it in place of the `ApiConfiguration` its generation carries, so one
 * provider moves them all.
 */
export const API_ROOT_URL = new InjectionToken<string>('API_ROOT_URL', {
  providedIn: 'root',
  factory: () => '',
});

/** The application's routes that the platform opens and compares the address with. */
export interface PlatformRoutes {
  /** The page a sign-in opens when it has no address to return to, and the error page links back to. */
  readonly home: string;
  /** The key page, which a 401 opens; it takes the address to return to as `returnUrl`. */
  readonly signIn: string;
  /** The error page, opened as `<error>/<status>` for a request without a complete answer or one the server failed. */
  readonly error: string;
}

export const PLATFORM_ROUTES = new InjectionToken<PlatformRoutes>('PLATFORM_ROUTES', {
  providedIn: 'root',
  factory: () => ({ home: '/', signIn: '/sign-in', error: '/error' }),
});

/** The platform's texts that name the application, its service or its installation; the rest are the platform's. */
export interface PlatformTexts {
  /** The application as the reader opens it: "Open … at the address the service is configured for." */
  readonly application: string;
  /** The key page's first sentence: why reading needs an API key. */
  readonly keyPurpose: string;
  /** The program that wrote the reader's key and the file it wrote, which the key page names. */
  readonly keyFile?: { readonly writtenBy: string; readonly path: string };
  /** The error page's line for a status (`0` for no complete response), ahead of the platform's own line for it. */
  readonly errors: Readonly<Record<string, string>>;
  /** The label of the error page's link to `PlatformRoutes.home`, which names the page the application has there. */
  readonly homeLink: string;
}

export const PLATFORM_TEXTS = new InjectionToken<PlatformTexts>('PLATFORM_TEXTS', {
  providedIn: 'root',
  factory: () => ({
    application: 'this application',
    keyPurpose: 'Reading this service needs an API key.',
    errors: {},
    homeLink: 'Back to the start page',
  }),
});
