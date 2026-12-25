import { ownValue } from '@dagnodes/atr-web-platform';
import { AtrReportKind } from '../../api/models';

/** The kinds this client shows. A kind added to the generated union does not compile until it is listed here. */
const KINDS: Record<AtrReportKind, true> = { Records: true, Text: true };

/**
 * True for a kind this client shows. The service's token can be another: a tab opened before an upgrade keeps the
 * earlier client, and a page then says the token and that it does not know it, not what it says of a known kind.
 */
export function isKnownKind(kind: string): kind is AtrReportKind {
  return ownValue(KINDS, kind) === true;
}
