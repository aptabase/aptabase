import { api } from "@fns/api";
import { useState } from "react";
import { SubscriptionStatusBadge } from "./SubscriptionStatusBadge";
import { BillingInfo, BillingSubscription } from "./useBilling";
import { Button } from "@components/Button";
import { formatDate } from "@fns/format-date";
import { PlanPicker } from "./PlanPicker";

type Props = {
  billing: BillingInfo;
};

export function CurrentPlan(props: Props) {
  const [loading, setLoading] = useState(false);
  const [loadingCheckout, setLoadingCheckout] = useState(false);
  const [pickingPlan, setPickingPlan] = useState(false);

  const status = props.billing.subscription?.status;
  const expiresOn = status === "cancelled" ? props.billing.subscription?.endsAt : undefined;
  const isExpired = status === "expired";
  const hasSubscription = !!props.billing.subscription;
  // With a single subscription the plan above already says everything
  const subscriptions = props.billing.subscriptions ?? [];
  const hasSeveral = subscriptions.length > 1;

  const open = async (path: string, setBusy: (busy: boolean) => void) => {
    setBusy(true);

    const response = await api.post<{ url: string }>(path);
    location.href = response.url;
  };

  const manage = () => open(`/_billing/portal`, setLoading);
  const checkout = () =>
    props.billing.planPicker ? setPickingPlan(true) : open(`/_billing/checkout`, setLoadingCheckout);

  return (
    <div className="flex flex-col space-y-1">
      <p className="flex items-center mb-1 justify-between">
        <span>{props.billing.plan.name}</span>
        {props.billing.plan.monthlyPrice > 0 && (
          <span>
            ${props.billing.plan.monthlyPrice.toLocaleString()} <span className="text-sm text-muted-foreground">/mo + Tax</span>
          </span>
        )}
      </p>
      <p className="flex flex-wrap items-center gap-x-4 gap-y-2 mb-1 justify-between -mr-2">
        {props.billing.plan.freeTrialEndsAt ? (
          <span className="text-sm space-x-1">
            <span className="text-muted-foreground">Free access until</span>
            <span>{new Date(props.billing.plan.freeTrialEndsAt).toLocaleDateString()}</span>
          </span>
        ) : (
          <span className="text-sm whitespace-nowrap">
            {props.billing.plan.monthlyEvents.toLocaleString()}{" "}
            <span className="text-muted-foreground">events / mo</span>
          </span>
        )}
        <span className="flex items-center gap-2 shrink-0 whitespace-nowrap">
          {/* With several subscriptions each row below has its own Manage button */}
          {hasSubscription && !hasSeveral && (
            <Button variant="secondary" size="xs" onClick={manage} loading={loading}>
              Manage Subscription
            </Button>
          )}
          <Button variant="secondary" size="xs" onClick={checkout} loading={loadingCheckout}>
            {hasSubscription ? "New Subscription" : "Upgrade"}
          </Button>
        </span>
      </p>
      <PlanPicker open={pickingPlan} onClose={() => setPickingPlan(false)} />
      {status && !isExpired && !hasSeveral && (
        <p className="flex items-center mb-1 justify-between text-xs">
          <SubscriptionStatusBadge status={status} />
          {expiresOn && <span className="text-muted-foreground">Expires on {formatDate(expiresOn)}</span>}
        </p>
      )}
      {hasSeveral && (
        <div className="pt-3">
          <p className="text-sm text-muted-foreground">
            This account has {subscriptions.length} subscriptions. Your plan comes from the one marked as in use.
          </p>
          <ul className="mt-2 divide-y border-t">
            {subscriptions.map((sub) => (
              <SubscriptionRow key={sub.id} subscription={sub} />
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}

function SubscriptionRow(props: { subscription: BillingSubscription }) {
  const [loading, setLoading] = useState(false);
  const sub = props.subscription;

  const manage = async () => {
    setLoading(true);

    const response = await api.post<{ url: string }>(`/_billing/portal?subscriptionId=${encodeURIComponent(sub.id)}`);
    location.href = response.url;
  };

  return (
    <li className="flex items-center justify-between gap-4 py-2 -mr-2 text-sm">
      <div className="flex flex-col">
        <span className="space-x-2">
          <span>{sub.planName}</span>
          {sub.current && <span className="text-xs text-muted-foreground">In use</span>}
        </span>
        <span className="text-xs flex flex-wrap gap-x-2">
          <SubscriptionStatusBadge status={sub.status} />
          <span className="text-muted-foreground whitespace-nowrap">
            {sub.monthlyEvents.toLocaleString()} events / mo · ${sub.monthlyPrice.toLocaleString()} / mo
          </span>
          {sub.status === "cancelled" && sub.endsAt && (
            <span className="text-muted-foreground whitespace-nowrap">
              {new Date(sub.endsAt) > new Date() ? "Expires on" : "Ended on"} {formatDate(sub.endsAt)}
            </span>
          )}
        </span>
      </div>
      <Button variant="secondary" size="xs" onClick={manage} loading={loading}>
        Manage
      </Button>
    </li>
  );
}
