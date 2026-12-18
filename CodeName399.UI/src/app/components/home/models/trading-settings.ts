export enum VwapProximityMode {
  Disabled = 'DISABLED',
  Absolute = 'ABSOLUTE',
  Percentage = 'PERCENTAGE',
}

export interface RawMarketDataSettings {
  enabled: boolean;
  storagePath: string;
  maximumZipSizeMb: number;
  rollOverAtPercent: number;
  recordOnlyDuringMarketHours: boolean;
}

/** Mirrors the API TradingConfiguration JSON contract. */
export interface TradingConfiguration {
  id: string;
  enableAutoTrading: boolean;
  enableNotification: boolean;
  enableStopLossExecution: boolean;
  maxTrades: number;
  stopLossPercent: number;
  minimumStockPrice: number;
  chargeCoverLowestPriceChangeCandles: number;
  requiredProfitPercent: number;
  marketOpenTime: string;
  marketCloseTime: string;
  tradingHolidays: string[];
  excludedSymbols: string[];
  maxCandidates: number;
  candleBatchSize: number;
  batchDelay: number;
  buyBatchSize: number;
  autoSquareOffMinutes: number;
  candleInterval: string;
  lastDailySummarySent: string | null;
  instrumentLoadedAt: string | null;
  marketTimeZoneId: string;
  webSocketHeartbeatSeconds: number;
  webSocketPongTimeoutSeconds: number;
  webSocketRetryInitialSeconds: number;
  webSocketRetryMaxSeconds: number;
  entryVwapProximityMode: VwapProximityMode;
  entryVwapAbsoluteThreshold: number | null;
  entryVwapPercentThreshold: number | null;
  visibleColumns: string[];
  autoSquareOff: boolean;
  paperTradingBalance: number;
  researchDataVersion: string;
  rawMarketData: RawMarketDataSettings;
}
