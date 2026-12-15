import { Button } from "@components/Button";
import { SessionsGridDisplay } from "@features/analytics/sessions/SessionsGridDisplay";
import { IconChevronLeft, IconChevronRight, IconChevronsLeft } from "@tabler/icons-react";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";
import { useLocation } from "react-router-dom";
import { HistoricalSessionsParams, SessionSortBy, historicalSessions } from "../query";
import { SessionFilters, firstPage, isPreviousPage, nextPage, previousPage, toggleSort } from "./sessions-paging";
import { UsersSessionsFilters } from "./UsersSessionsFilters";

const SESSIONS_PAGE_SIZE = 10;

type Props = {
  appId: string;
  buildMode: "release" | "debug";
};

type TopFilterValue = {
  eventName?: string;
  osName?: string;
  country?: string;
  appVersion?: string;
};

export function UserSessionsList(props: Props) {
  const location = useLocation();
  const locationStateFilters = location.state?.sessionFilters;
  const [sessionFilters, setSessionFilters] = useState<SessionFilters>(locationStateFilters || {});
  const [topFilters, setTopFilters] = useState<TopFilterValue>({});

  const requestParams: HistoricalSessionsParams = useMemo(() => {
    const countryCode = !topFilters.country ? "" : topFilters.country;
    const appVersion = !topFilters.appVersion ? "" : topFilters.appVersion;
    const allParams: HistoricalSessionsParams = {
      appId: props.appId,
      buildMode: props.buildMode,
      ...sessionFilters,
      eventName: topFilters.eventName,
      osName: topFilters.osName,
      countryCode,
      appVersion,
    };

    const params = Object.fromEntries(Object.entries(allParams).filter(([_, v]) => v != null));
    return params as HistoricalSessionsParams;
  }, [props, sessionFilters, topFilters]);

  const { data, isSuccess, isPlaceholderData } = useQuery({
    queryKey: ["historical-sessions", props.appId, props.buildMode, sessionFilters, topFilters],
    queryFn: () => historicalSessions(requestParams),
    placeholderData: keepPreviousData,
  });

  const sessions = [...(data || [])];
  if (isPreviousPage(sessionFilters)) {
    sessions.reverse();
  }

  // When we reach first page and hit previous one more time
  useEffect(() => {
    if (isSuccess && sessions.length === 0 && isPreviousPage(sessionFilters)) {
      setSessionFilters(firstPage(sessionFilters));
    }
  }, [sessions]);

  // Data for pager
  const firstSession = sessions[0];
  const lastSession = sessions[sessions.length - 1];
  const previousPageClick = () => {
    setSessionFilters(firstSession ? previousPage(sessionFilters, firstSession) : firstPage(sessionFilters));
  };
  const nextPageClick = () => {
    if (lastSession) setSessionFilters(nextPage(sessionFilters, lastSession));
  };
  const firstPageClick = () => {
    setSessionFilters(firstPage(sessionFilters));
  };
  const sortClick = (column: SessionSortBy) => {
    setSessionFilters(toggleSort(sessionFilters, column));
  };

  return (
    <div className="flex flex-col min-h-[calc(100vh-120px)]">
      <UsersSessionsFilters appId={props.appId} onFiltersChange={setTopFilters} />
      <div className="mb-auto">
        <SessionsGridDisplay
          appId={props.appId}
          sessions={sessions}
          sessionFilters={sessionFilters}
          onSort={sortClick}
          isLoading={isPlaceholderData}
        />
      </div>

      <div className="flex justify-end mt-4 mr-16 ">
        {!!sessionFilters.sessionId && (
          <Button disabled={isPlaceholderData} variant="ghost" onClick={firstPageClick}>
            <IconChevronsLeft></IconChevronsLeft>
            First
          </Button>
        )}
        {(!!sessionFilters.sessionId || isPlaceholderData) && (
          <Button disabled={isPlaceholderData} variant="ghost" onClick={previousPageClick}>
            <IconChevronLeft></IconChevronLeft>
            Previous
          </Button>
        )}
        {(sessions.length >= SESSIONS_PAGE_SIZE || isPlaceholderData) && (
          <Button disabled={isPlaceholderData} variant="ghost" onClick={nextPageClick}>
            Next
            <IconChevronRight></IconChevronRight>
          </Button>
        )}
      </div>
    </div>
  );
}
