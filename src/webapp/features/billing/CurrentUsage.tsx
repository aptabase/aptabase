import { UsageBar } from "@components/UsageBar";

const months = [
  "January",
  "February",
  "March",
  "April",
  "May",
  "June",
  "July",
  "August",
  "September",
  "October",
  "November",
  "December",
];

type Props = {
  month: number;
  year: number;
  usage: number;
  quota: number;
  // What is being counted, events unless said otherwise
  title?: string;
  unit?: string;
};

export function CurrentUsage(props: Props) {
  return (
    <div className="flex flex-col h-full justify-between gap-2">
      <div className="flex items-center justify-between">
        <span>{props.title ?? "Events"}</span>
        <span className="text-sm text-muted-foreground">
          {months[props.month - 1]} {props.year}
        </span>
      </div>
      <UsageBar used={props.usage} allowance={props.quota} unit={props.unit ?? "events"} />
    </div>
  );
}
