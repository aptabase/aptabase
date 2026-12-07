import { Button } from "@components/Button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@components/Dialog";
import { ErrorState } from "@components/ErrorState";
import { LoadingState } from "@components/LoadingState";
import { api } from "@fns/api";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";

type Plan = {
  variantId: number;
  name: string;
  monthlyEvents: number;
  monthlyPrice: number;
};

type Props = {
  open: boolean;
  onClose: () => void;
};

// Lists the plans on sale and sends the customer to the checkout of the one they pick
export function PlanPicker(props: Props) {
  const [picked, setPicked] = useState<number | undefined>();

  const { data, isLoading, isError } = useQuery({
    queryKey: ["billing-plans"],
    queryFn: () => api.get<Plan[]>(`/_billing/plans`),
    enabled: props.open,
  });

  const checkout = async (plan: Plan) => {
    setPicked(plan.variantId);

    try {
      const response = await api.post<{ url: string }>(`/_billing/checkout?variantId=${plan.variantId}`);
      location.href = response.url;
    } catch {
      setPicked(undefined);
    }
  };

  return (
    <Dialog open={props.open} onOpenChange={(open) => !open && props.onClose()}>
      <DialogContent className="max-h-[90vh] overflow-y-auto">
        <DialogHeader>
          <DialogTitle>Choose a plan</DialogTitle>
          <DialogDescription>Billed monthly. You can switch plan or cancel at any time.</DialogDescription>
        </DialogHeader>
        {isLoading && <LoadingState />}
        {isError && <ErrorState />}
        {data && data.length === 0 && (
          <p className="text-sm text-muted-foreground">No plans are available right now.</p>
        )}
        {data && data.length > 0 && (
          <ul className="divide-y border-y">
            {data.map((plan) => (
              <li key={plan.variantId} className="flex items-center justify-between gap-4 py-2 text-sm">
                <span>
                  {plan.monthlyEvents.toLocaleString()} <span className="text-muted-foreground">events / mo</span>
                </span>
                <span className="flex items-center gap-3 whitespace-nowrap">
                  <span>
                    ${plan.monthlyPrice.toLocaleString()} <span className="text-muted-foreground">/mo + Tax</span>
                  </span>
                  <Button
                    variant="secondary"
                    size="xs"
                    onClick={() => checkout(plan)}
                    loading={picked === plan.variantId}
                    disabled={picked !== undefined}
                  >
                    Select
                  </Button>
                </span>
              </li>
            ))}
          </ul>
        )}
      </DialogContent>
    </Dialog>
  );
}
