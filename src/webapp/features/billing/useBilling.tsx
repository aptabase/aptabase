import { UseQueryResult, useQuery } from "@tanstack/react-query";
import { api } from "@fns/api";
import { isBillingEnabled } from "@features/env";

export type BillingSubscription = {
  // The payment provider's id of the subscription
  id: string;
  status: string;
  endsAt?: string;
  planName: string;
  monthlyEvents: number;
  monthlyPrice: number;
  // The subscription the account's plan comes from
  current: boolean;
};

export type BillingInfo = {
  usage: number;
  month: number;
  year: number;
  state: "OK" | "OVERUSE";
  subscription?: {
    status: string;
    endsAt: string;
  };
  subscriptions?: BillingSubscription[];
  // The account's monthly error allowance
  errors?: {
    usage: number;
    quota: number;
  };
  // Whether the plan is picked in the app before the checkout opens
  planPicker?: boolean;
  plan: {
    name: string;
    monthlyPrice: number;
    monthlyEvents: number;
    freeTrialEndsAt?: string;
  };
};

export type BillingHistoricalUsage = {
  date: string;
  events: number;
};

export function useBilling(): UseQueryResult<BillingInfo> {
  return useQuery({ queryKey: ["billing"], queryFn: () => api.get<BillingInfo>(`/_billing`), refetchOnMount: true });
}

export function useHistoricalData(): UseQueryResult<BillingHistoricalUsage[]> {
  return useQuery({
    queryKey: ["billing-historical"],
    queryFn: () => api.get<BillingHistoricalUsage[]>(`/_billing/historical`),
  });
}

export function useBillingState(): "OK" | "OVERUSE" {
  if (!isBillingEnabled) return "OK";

  const { data } = useBilling();
  return data?.state ?? "OK";
}
