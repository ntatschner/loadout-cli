// The key a control sends with the job it starts, so it can find that job
// again after the page has gone and come back. One helper for every control,
// so two controls cannot drift into the same key: each part is encoded, and
// a slash inside a part cannot be read as the boundary between two.

/** `page/control/subject`, each part encoded; the subject is left off where there is none. */
export function originOf(page: string, control: string, subject?: string | null): string {
  const parts = [page, control, ...(subject ? [subject] : [])];

  return parts.map((part) => encodeURIComponent(part)).join('/');
}

/** The page an origin key was made on, so a job can offer to go back to where it started. */
export function pageOfOrigin(origin: string | null | undefined): string | null {
  if (!origin) {
    return null;
  }

  const first = origin.split('/')[0];

  try {
    return first ? decodeURIComponent(first) : null;
  } catch {
    return null;
  }
}
