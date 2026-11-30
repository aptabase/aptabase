import { Button } from "@components/Button";
import { IconAlertTriangle } from "@tabler/icons-react";
import { Link } from "react-router-dom";

type Props = {
  reason: string;
  // Adds the way out: a button to the billing page for the owner, and how to reach us when
  // the lock looks wrong. Off on the home page, where the whole card is already a link.
  showActions?: boolean;
  isOwner?: boolean;
};

const titles: Record<string, string> = {
  B: "App is locked due to billing",
  O: "App is locked due to overuse",
  T: "Expired Trial",
};

const desriptions: Record<string, string> = {
  B: "Upgrade to a suitable plan to unlock",
  O: "Upgrade to a suitable plan to unlock",
  T: "Subscribe to unlock",
};

export function AppLockedContent(props: Props) {
  const title = titles[props.reason] || "App is locked";
  const description = desriptions[props.reason] || "Contact support to unlock";

  return (
    <>
      <IconAlertTriangle className="text-warning h-5 w-5" />
      <div>
        <p className="text-center">{title}</p>
        <p className="text-center text-muted-foreground">{description}</p>
        {props.showActions && (
          <div className="flex flex-col items-center gap-3 mt-4">
            {props.isOwner && (
              <Button asChild size="sm">
                <Link to="/billing">Go to Billing</Link>
              </Button>
            )}
            <p className="text-center text-muted-foreground text-sm">
              Still locked after upgrading? Email{" "}
              <a className="underline hover:text-foreground" href="mailto:hi@aptabase.com">
                hi@aptabase.com
              </a>
            </p>
          </div>
        )}
      </div>
    </>
  );
}
