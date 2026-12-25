/*
 * @dagnodes/atr-web-platform: the client of the platform's contracts, with no ATR type. The session endpoints (the
 * sign-in page, the sign-out, the session client), the envelope (`ApiError`, `unwrap`, the error interceptor, the
 * error page and the error boxes) and the paging contract (the pager); an application configures them through the tokens of
 * `configuration.ts`.
 */
export type { ResponseError, ResponseStatus } from './api/models';
export * from './lib/core/api-error';
export * from './lib/core/configuration';
export * from './lib/core/error-list';
export * from './lib/core/error.interceptor';
export * from './lib/core/pager';
export * from './lib/core/session-api';
export * from './lib/pages/error';
export * from './lib/pages/sign-in';
export * from './lib/shared/error-boxes';
export * from './lib/shared/own';
export * from './lib/shared/refresh';
export * from './lib/shared/sign-out';
export * from './lib/shared/time';
