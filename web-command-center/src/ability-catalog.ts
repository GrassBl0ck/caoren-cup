import { AbilityId, ChargeModel } from './types';
import contract from './ability-catalog-contract.json';

export const ABILITY_CATALOG_VERSION = contract.catalogVersion;

export interface AbilityCatalogEntry {
    id: AbilityId;
    name: string;
    passiveDescription: string;
    activeDescription: string;
    chargeModel: ChargeModel;
    catalogVersion: string;
    globalUnique?: boolean;
}

const ABILITY_CATALOG: ReadonlyArray<Readonly<AbilityCatalogEntry>> = Object.freeze(
    contract.roles.map(role => Object.freeze({
        ...role,
        id: role.id as AbilityId,
        chargeModel: role.chargeModel as ChargeModel,
        catalogVersion: ABILITY_CATALOG_VERSION,
    })),
);

export const getAbilityCatalog = (): AbilityCatalogEntry[] => ABILITY_CATALOG.map((ability) => ({ ...ability }));
