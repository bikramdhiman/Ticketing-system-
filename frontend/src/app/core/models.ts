export interface EventSummary {
  id: string;
  name: string;
  venue: string;
  city: string;
  startsAt: string;
  fromPriceMinorUnits: number;
  currency: string;
}

export interface SeatView {
  seatId: string;
  row: string;
  number: number;
}

export interface SeatMapSection {
  section: string;
  priceMinorUnits: number;
  currency: string;
  seats: SeatView[];
}

export interface SeatMap {
  eventId: string;
  sections: SeatMapSection[];
}

export interface Reservation {
  id: string;
  eventId: string;
  status: string;
  expiresAt: string;
  totalMinorUnits: number;
  currency: string;
  seatIds: string[];
}

export interface Payment {
  reservationId: string;
  status: string;
  amountMinorUnits: number;
  currency: string;
  failureReason: string | null;
}

export interface ProposalSeat {
  seatId: string;
  section: string;
  row: string;
  number: number;
  priceMinorUnits: number;
}

/** What the assistant suggests. Nothing is held or charged until the customer confirms it. */
export interface Proposal {
  proposalId: string;
  eventId: string;
  eventName: string | null;
  seats: ProposalSeat[];
  totalMinorUnits: number;
  currency: string;
  expiresAt: string;
}

export interface ChatReply {
  conversationId: string;
  reply: string;
  proposal: Proposal | null;
}

/** Where somebody stands in an event's waiting room. "open" means the event has no queue. */
export interface QueueStatus {
  state: 'open' | 'waiting' | 'admitted' | 'not-queued';
  position: number | null;
  estimatedSeconds: number | null;
  /** The pass to show when booking. Only present once admitted. */
  pass: string | null;
}

/** The code Booking answers with when a protected event is booked without a pass. */
export const WAITING_ROOM_REQUIRED = 'waiting_room.required';

/** A reservation that has not been paid yet is the only one that can still change. */
export const isFinished = (status: string): boolean => status !== 'Pending';
