import { LiveRecentSession, SessionSortBy, SortDirection } from "../query";

// Which page of the sessions table is shown, and in which order.
// Without sortBy, sessions are listed by start time (newest first) and the cursor is startDate/endDate.
// With sortBy, the cursor is the value of the sorted column: sortValueFrom/sortValueTo.
export type SessionFilters = {
  sortBy?: SessionSortBy;
  sortDirection?: SortDirection;
  startDate?: string;
  endDate?: string;
  sortValueFrom?: number;
  sortValueTo?: number;
  sessionId?: string;
};

// descending -> ascending -> default order. Always goes back to the first page.
export function toggleSort(current: SessionFilters, column: SessionSortBy): SessionFilters {
  if (current.sortBy !== column) return { sortBy: column, sortDirection: "desc" };
  if (current.sortDirection === "desc") return { sortBy: column, sortDirection: "asc" };
  return {};
}

export function firstPage({ sortBy, sortDirection }: SessionFilters): SessionFilters {
  return sortBy ? { sortBy, sortDirection } : {};
}

export function nextPage(current: SessionFilters, lastSession: LiveRecentSession): SessionFilters {
  return pageFrom(current, lastSession, isAscending(current));
}

export function previousPage(current: SessionFilters, firstSession: LiveRecentSession): SessionFilters {
  return pageFrom(current, firstSession, !isAscending(current));
}

// "from" cursors are returned in ascending order and "to" cursors in descending order,
// so a previous page always arrives in the opposite order of the table.
export function isPreviousPage(current: SessionFilters): boolean {
  if (!current.sortBy) return current.startDate !== undefined;
  return (isAscending(current) ? current.sortValueTo : current.sortValueFrom) !== undefined;
}

function isAscending(filters: SessionFilters): boolean {
  return filters.sortBy !== undefined && filters.sortDirection === "asc";
}

function pageFrom(current: SessionFilters, session: LiveRecentSession, ascending: boolean): SessionFilters {
  const page = { ...firstPage(current), sessionId: session.id };

  if (!current.sortBy) {
    return ascending ? { ...page, startDate: session.startedAt } : { ...page, endDate: session.startedAt };
  }

  const value = current.sortBy === "duration" ? session.duration : session.eventsCount;
  return ascending ? { ...page, sortValueFrom: value } : { ...page, sortValueTo: value };
}
